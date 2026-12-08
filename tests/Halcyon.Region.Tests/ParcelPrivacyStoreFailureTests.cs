using System;
using System.Collections.Generic;
using System.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A failed read or write of a parcel's privacy settings is not swallowed (handoff brief 123 item P1, review). A region that read nothing would load every parcel with the open defaults, and the
    /// region's start stores each parcel again, which removes the row of every parcel that now reads open: one transient error would open every closed parcel for good. So, like the land
    /// statements beside them, the read and the write retry once and then let the failure out, and the parcel keeps what it had. The statements are run through the store's own
    /// <c>ExecuteReader</c> and <c>ExecuteNonQuery</c> (the retry lives there), and the two <c>...Executor</c> hooks stand in for the database: a statement that fails is a statement whose executor throws a
    /// <see cref="MySqlException"/>. What a database itself does with the rows is tested in <c>ParcelPrivacyStoreTests</c>, which needs MySQL.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyStoreFailureTests
    {
        private static MySqlException Lost()
        {
            // MySqlConnector makes its exceptions itself (the constructors are internal): an instance of the type is all a catch clause looks at
            return (MySqlException)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MySqlException));
        }

        private static MySqlConnection Connection()
        {
            return new MySqlConnection("Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none");   // never opened: the executors stand in
        }

        private static IDataReader RowsOf(bool seeAvs, UUID parcel)
        {
            DataTable table = new DataTable();
            table.Columns.Add("parcel_id", typeof(string));
            table.Columns.Add("see_avs", typeof(int));
            table.Columns.Add("any_av_sounds", typeof(int));
            table.Columns.Add("group_av_sounds", typeof(int));
            table.Rows.Add(parcel.ToString(), seeAvs ? 1 : 0, 1, 1);
            return table.CreateDataReader();
        }

        [Test]
        public void AFailedReadOfTheSettingsIsNotSwallowedSoNoParcelLoadsOpenByDefault()
        {
            int attempts = 0;
            MySQLDataStore store = new MySQLDataStore { ReaderExecutor = c => { attempts++; throw Lost(); } };
            LandData closed = new LandData { GlobalID = UUID.Random(), SeeAVs = false };
            using MySqlConnection connection = Connection();

            Assert.That(() => store.LoadParcelPrivacy(connection, UUID.Random(), new List<LandData> { closed }), Throws.TypeOf<MySqlException>(), "the load fails as the land read beside it would");
            Assert.That(attempts, Is.EqualTo(2), "after the one retry the land statements make");
            Assert.That(closed.SeeAVs, Is.False, "and the parcel was not touched");
        }

        [Test]
        public void AReadThatFailsOnceIsRetriedAndTheClosedParcelStaysClosed()
        {
            int attempts = 0;
            LandData parcel = new LandData { GlobalID = UUID.Random() };
            MySQLDataStore store = new MySQLDataStore { ReaderExecutor = c => { if (++attempts == 1) throw Lost(); return RowsOf(false, parcel.GlobalID); } };
            using MySqlConnection connection = Connection();

            store.LoadParcelPrivacy(connection, UUID.Random(), new List<LandData> { parcel });

            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(parcel.SeeAVs, Is.False, "the setting was read on the second try");
        }

        [Test]
        public void AFailedWriteOfTheSettingsOfAClosedParcelIsNotSwallowed()
        {
            int attempts = 0;
            MySQLDataStore store = new MySQLDataStore { NonQueryExecutor = c => { attempts++; throw Lost(); } };
            using MySqlConnection connection = Connection();

            Assert.That(() => store.StoreParcelPrivacy(connection, new LandData { GlobalID = UUID.Random(), SeeAVs = false }, UUID.Random()), Throws.TypeOf<MySqlException>());
            Assert.That(attempts, Is.EqualTo(2), "after one retry");
        }

        [Test]
        public void AFailedRemovalOfTheRowOfAnOpenParcelIsNotSwallowedEither()
        {
            MySQLDataStore store = new MySQLDataStore { NonQueryExecutor = c => throw Lost() };
            using MySqlConnection connection = Connection();

            Assert.That(() => store.StoreParcelPrivacy(connection, new LandData { GlobalID = UUID.Random() }, UUID.Random()), Throws.TypeOf<MySqlException>(), "an open parcel's row is deleted, and a delete that failed leaves a closed parcel closed in the table: the parcel's own save must not say it succeeded");
        }

        [Test]
        public void AWriteThatFailsOnceIsRetriedAndSucceeds()
        {
            int attempts = 0;
            string sql = null;
            MySQLDataStore store = new MySQLDataStore { NonQueryExecutor = c => { sql = c.CommandText; if (++attempts == 1) throw Lost(); } };
            using MySqlConnection connection = Connection();

            store.StoreParcelPrivacy(connection, new LandData { GlobalID = UUID.Random(), SeeAVs = false }, UUID.Random());

            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(sql, Does.StartWith("INSERT INTO parcel_privacy"));
        }
    }
}
