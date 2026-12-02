using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <see cref="MySQLNotecardRecords"/> against MySQL (handoff brief 48 stage 2 item 2): the record of the items embedded in notecards, written once
    /// in one transaction, read by primary key, and a failed read that is never "legacy".
    /// </summary>
    [TestFixture]
    public class NotecardRecordsTests
    {
        private MySQLNotecardRecords m_records;

        [SetUp]
        public void SetUp()
        {
            m_records = new MySQLNotecardRecords(HalcyonDatabase.CoreConnectionString);
        }

        private static long Scalar(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        private static void Execute(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private static NotecardEmbeddedRow Row(UUID item, string name = "texture", uint baseMask = 0x7E000, uint current = 0x7E000, uint next = 0x7E000)
        {
            return new NotecardEmbeddedRow
            {
                ItemId = item, AssetId = UUID.Random(), AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, Flags = 0, Name = name,
                Description = "a description", CreatorId = UUID.Random().ToString(), SaverId = UUID.Random(), BaseMask = baseMask, CurrentMask = current, NextMask = next,
                Source = NotecardEmbeddedRow.SourceAcceptedAtSave,
            };
        }

        [Test]
        public void ARecordIsWrittenAndFoundWithTheItemsOwnFields()
        {
            UUID asset = UUID.Random();
            UUID saver = UUID.Random();
            NotecardEmbeddedRow row = Row(UUID.Random(), "A \U0001F600 emoji name");
            row.SaverId = saver;

            m_records.Record(asset, saver, 3, new[] { row });

            NotecardFind found = m_records.Find(asset, row.ItemId);
            Assert.That(found.Kind, Is.EqualTo(NotecardFindKind.Accepted));
            Assert.That(found.Row.AssetId, Is.EqualTo(row.AssetId));
            Assert.That(found.Row.Name, Is.EqualTo(row.Name), "utf8mb4: an emoji is stored whole");
            Assert.That(found.Row.CreatorId, Is.EqualTo(row.CreatorId));
            Assert.That(found.Row.SaverId, Is.EqualTo(saver));
            Assert.That((found.Row.BaseMask, found.Row.CurrentMask, found.Row.NextMask), Is.EqualTo((0x7E000u, 0x7E000u, 0x7E000u)));
            Assert.That(found.Row.Source, Is.EqualTo(1));
            Assert.That(Scalar("SELECT embedded_count * 10 + accepted_count FROM notecard_checked WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(31), "what the save saw");
        }

        [Test]
        public void AnItemThatWasNotAcceptedInACheckedNotecardIsNotAcceptedAndAnUnrecordedNotecardIsLegacy()
        {
            UUID checkedAsset = UUID.Random();
            m_records.Record(checkedAsset, UUID.Random(), 2, Array.Empty<NotecardEmbeddedRow>());

            Assert.That(m_records.Find(checkedAsset, UUID.Random()).Kind, Is.EqualTo(NotecardFindKind.NotAccepted), "checked when it was saved, nothing accepted: refused");
            Assert.That(m_records.Find(UUID.Random(), UUID.Random()).Kind, Is.EqualTo(NotecardFindKind.Legacy), "no record at all: saved before the record existed");
        }

        [Test]
        public void ARetriedRecordWritesTheSameRowsAndChangesNothing()
        {
            UUID asset = UUID.Random();
            UUID saver = UUID.Random();
            NotecardEmbeddedRow row = Row(UUID.Random());
            m_records.Record(asset, saver, 1, new[] { row });

            NotecardEmbeddedRow different = Row(row.ItemId, "another name", 0x1u, 0x1u, 0x1u);
            m_records.Record(asset, UUID.Random(), 9, new[] { different });

            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(1));
            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(1));
            NotecardFind found = m_records.Find(asset, row.ItemId);
            Assert.That(found.Row.Name, Is.EqualTo(row.Name), "a row is never updated: the first write stands");
            Assert.That(found.Row.BaseMask, Is.EqualTo(row.BaseMask));
            Assert.That(Scalar("SELECT embedded_count FROM notecard_checked WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(1));
        }

        [Test]
        public void ARecordThatCannotBeWrittenIsOneTransactionAndLeavesNothingBehind()
        {
            UUID asset = UUID.Random();
            UUID second = UUID.Random();
            Execute("DROP TRIGGER IF EXISTS notecard_embedded_fail");
            Execute("CREATE TRIGGER notecard_embedded_fail BEFORE INSERT ON notecard_embedded FOR EACH ROW BEGIN IF NEW.item_id = '" + second + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'a test failure'; END IF; END");
            try
            {
                Assert.Throws<NotecardRecordException>(() => m_records.Record(asset, UUID.Random(), 2, new[] { Row(UUID.Random()), Row(second) }));
            }
            finally
            {
                Execute("DROP TRIGGER IF EXISTS notecard_embedded_fail");
            }

            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(0), "the first row was rolled back");
            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(0), "and so was the checked row: the notecard is still unrecorded");
            Assert.That(new MySQLNotecardRecords(HalcyonDatabase.CoreConnectionString).Find(asset, UUID.Random()).Kind, Is.EqualTo(NotecardFindKind.Legacy));
        }

        [Test]
        public void AFailedReadThrowsAndIsNeverTakenForLegacy()
        {
            MySQLNotecardRecords away = new MySQLNotecardRecords(HalcyonDatabase.ServerConnectionString + "Database=halcyon_no_such_database;");

            Assert.Throws<NotecardRecordException>(() => away.Find(UUID.Random(), UUID.Random()));
            Assert.Throws<NotecardRecordException>(() => away.RowsOf(UUID.Random()));
            Assert.Throws<NotecardRecordException>(() => away.FindHeldItems(UUID.Random(), new[] { UUID.Random() }));
            Assert.Throws<NotecardRecordException>(() => away.Record(UUID.Random(), UUID.Random(), 0, Array.Empty<NotecardEmbeddedRow>()));
            Assert.That(Assert.Throws<NotecardRecordException>(() => away.Find(UUID.Random(), UUID.Random())).Message, Is.EqualTo("The notecard record could not be read or written."), "a fixed message");
        }

        [Test]
        public void ABridgedRowIsWrittenOnceAndLeavesTheNotecardLegacyForItsOtherItems()
        {
            UUID asset = UUID.Random();
            NotecardEmbeddedRow row = Row(UUID.Random());
            row.Source = NotecardEmbeddedRow.SourceBridged;

            m_records.RecordBridged(asset, row);
            NotecardEmbeddedRow again = Row(row.ItemId, "another");
            again.Source = NotecardEmbeddedRow.SourceBridged;
            m_records.RecordBridged(asset, again);

            NotecardFind found = m_records.Find(asset, row.ItemId);
            Assert.That(found.Kind, Is.EqualTo(NotecardFindKind.Accepted));
            Assert.That(found.Row.Source, Is.EqualTo(2));
            Assert.That(found.Row.Name, Is.EqualTo(row.Name), "the first writer wins");
            Assert.That(m_records.Find(asset, UUID.Random()).Kind, Is.EqualTo(NotecardFindKind.Legacy), "no checked row: the other items of the notecard are bridged on their own");
        }

        [Test]
        public void TheRowsOfAReplacedNotecardAreCarriedToTheNewAssetAsTheyAreAndACarryOfNothingWritesNothing()
        {
            UUID from = UUID.Random(), to = UUID.Random();
            NotecardEmbeddedRow row = Row(UUID.Random(), "carried");
            row.Source = NotecardEmbeddedRow.SourceBridged;
            m_records.Record(from, row.SaverId, 1, new[] { row });

            m_records.CarryRows(from, to);
            m_records.CarryRows(from, to);
            m_records.CarryRows(UUID.Random(), UUID.Random());

            NotecardEmbeddedRow carried = m_records.Find(to, row.ItemId).Row;
            Assert.That((carried.SaverId, carried.Name, carried.BaseMask, carried.Source), Is.EqualTo((row.SaverId, "carried", row.BaseMask, 2)), "the earlier saver, masks and source");
            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", to.ToString())), Is.EqualTo(1), "a retry changes nothing");
            Assert.That(Scalar("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", to.ToString())), Is.EqualTo(0), "carrying does not mark the new asset checked");

            MySQLNotecardRecords away = new MySQLNotecardRecords(HalcyonDatabase.ServerConnectionString + "Database=halcyon_no_such_database;");
            Assert.Throws<NotecardRecordException>(() => away.CarryRows(from, UUID.Random()));
        }

        [Test]
        public void TheRowsOfANotecardAreReadForRuleB()
        {
            UUID asset = UUID.Random();
            NotecardEmbeddedRow one = Row(UUID.Random());
            NotecardEmbeddedRow two = Row(UUID.Random());
            m_records.Record(asset, UUID.Random(), 2, new[] { one, two });

            Assert.That(m_records.RowsOf(asset).Select(r => r.ItemId), Is.EquivalentTo(new[] { one.ItemId, two.ItemId }));
            Assert.That(m_records.RowsOf(UUID.Random()), Is.Empty);
        }

        [Test]
        public void TheItemsASaverHoldsAreReadInOneQueryAndOnlyTheirOwn()
        {
            UUID owner = UUID.Random();
            UUID other = UUID.Random();
            UUID mine = UUID.Random();
            UUID theirs = UUID.Random();
            UUID asset = UUID.Random();
            string insert = "INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, inventoryBasePermissions, " +
                "inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) VALUES ('{0}', 0, 'held texture', 'a description', 581632, 581632, 0, '{1}', 581632, 0, 1, '{2}', '{3}', '{4}', 0, 7)";
            Execute(string.Format(insert, asset, other, mine, owner, UUID.Random()));
            Execute(string.Format(insert, asset, other, theirs, other, UUID.Random()));

            IReadOnlyCollection<InventoryItemBase> held = m_records.FindHeldItems(owner, new[] { mine, theirs, UUID.Random() });

            InventoryItemBase item = held.Single();
            Assert.That(item.ID, Is.EqualTo(mine));
            Assert.That(item.Owner, Is.EqualTo(owner));
            Assert.That(item.AssetID, Is.EqualTo(asset));
            Assert.That((item.AssetType, item.InvType, item.BasePermissions, item.CurrentPermissions, item.NextPermissions, item.Flags), Is.EqualTo((0, 0, 581632u, 581632u, 581632u, 7u)));
            Assert.That(item.Name, Is.EqualTo("held texture"));
            Assert.That(item.CreatorId, Is.EqualTo(other.ToString()));
            Assert.That(m_records.FindHeldItems(owner, Array.Empty<UUID>()), Is.Empty);
        }
    }
}
