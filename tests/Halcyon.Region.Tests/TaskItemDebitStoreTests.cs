using System;
using System.Data;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Data.MySQL;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the region database keeps of a script's <c>PERMISSION_DEBIT</c> (handoff brief 105 batch S1-11, SECURITY, finding of the independent review). The row stores one bit, <c>canDebitOwner</c>, and no granter;
    /// a row read back names the item's owner as the granter. Written for any grant that held the bit, a grant by a stranger (a script may ask any avatar) became the owner's own after a restart, and the script
    /// then paid out of the owner's account with no dialog. Now the bit is written only for a grant the item's owner made. The column and its meaning are unchanged (rule 5: the store only writes less).
    /// </summary>
    [TestFixture]
    public class TaskItemDebitStoreTests
    {
        private const int Debit = 2;   // PERMISSION_DEBIT

        private static readonly UUID Owner = UUID.Random();

        private static TaskInventoryItem Item(UUID granter, int mask)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(), ParentPartID = UUID.Random(), ParentID = UUID.Random(), AssetID = UUID.Random(), Name = "script", Description = "", OwnerID = Owner, CreatorID = Owner,
                PermsGranter = granter, PermsMask = mask,
            };
        }

        /// <summary>The value the store writes to the canDebitOwner column for an item (the private static the bulk and single stores both use).</summary>
        private static int Written(TaskInventoryItem item)
        {
            MethodInfo fill = typeof(MySQLDataStore).GetMethod("FillItemCommandNumbered", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(fill, Is.Not.Null, "the store's item writer");
            using (MySqlCommand cmd = new MySqlCommand())
            {
                fill.Invoke(null, new object[] { cmd, item, 0 });
                MySqlParameter p = cmd.Parameters.Cast<MySqlParameter>().Single(x => x.ParameterName.IndexOf("canDebitOwner", StringComparison.OrdinalIgnoreCase) >= 0);
                return Convert.ToInt32(p.Value);
            }
        }

        /// <summary>What the store gives back for a row that holds the written bit (the private static the loader uses).</summary>
        private static TaskInventoryItem Read(TaskInventoryItem original, int canDebitOwner)
        {
            DataTable table = new DataTable();
            string[] columns = { "itemID", "primID", "assetID", "parentFolderID", "invType", "assetType", "name", "description", "creationDate", "creatorID", "ownerID", "lastOwnerID", "groupID",
                "nextPermissions", "currentPermissions", "basePermissions", "everyonePermissions", "groupPermissions", "flags", "canDebitOwner", "acquiredDate" };
            foreach (string c in columns)
                table.Columns.Add(c, typeof(object));
            table.Rows.Add(original.ItemID.ToString(), original.ParentPartID.ToString(), original.AssetID.ToString(), original.ParentID.ToString(), 10, 10, "script", "", 0u,
                original.CreatorID.ToString(), original.OwnerID.ToString(), UUID.Zero.ToString(), UUID.Zero.ToString(), 0u, 0u, 0u, 0u, 0u, 0u, canDebitOwner, DBNull.Value);   // the last column is region upgrade 5's, NULL: no time recorded
            IDataReader reader = table.CreateDataReader();
            reader.Read();
            MethodInfo build = typeof(MySQLDataStore).GetMethod("BuildItem", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(build, Is.Not.Null, "the store's item reader");
            return (TaskInventoryItem)build.Invoke(null, new object[] { reader });
        }

        [Test]
        public void ADebitGrantTheOwnerMadeIsWrittenAndReadBackAsTheOwners()
        {
            TaskInventoryItem item = Item(Owner, Debit);
            Assert.That(Written(item), Is.EqualTo(1));
            TaskInventoryItem back = Read(item, 1);
            Assert.That(back.PermsGranter, Is.EqualTo(Owner));
            Assert.That(back.PermsMask & Debit, Is.EqualTo(Debit));
        }

        [Test]
        public void ADebitGrantAStrangerMadeIsNotWrittenSoItCannotBecomeTheOwnersAfterARestart()
        {
            TaskInventoryItem item = Item(UUID.Random(), Debit | 16);
            Assert.That(Written(item), Is.EqualTo(0), "no bit for a grant that was not the owner's");
            TaskInventoryItem back = Read(item, Written(item));
            Assert.That(back.PermsMask & Debit, Is.EqualTo(0), "the reloaded script holds no debit permission");
            Assert.That(back.PermsGranter, Is.Not.EqualTo(Owner), "and the owner is not made the granter");
        }

        [Test]
        public void ANoGrantAndAGrantOfOtherThingsWriteNoBit()
        {
            Assert.That(Written(Item(UUID.Zero, 0)), Is.EqualTo(0));
            Assert.That(Written(Item(Owner, 16 | 4)), Is.EqualTo(0));
            Assert.That(Written(Item(UUID.Random(), 16 | 4)), Is.EqualTo(0));
        }

        [Test]
        public void ADebitMaskWithNoGranterWritesNoBit()
        {
            Assert.That(Written(Item(UUID.Zero, Debit)), Is.EqualTo(0), "a mask nobody granted");
        }
    }
}
