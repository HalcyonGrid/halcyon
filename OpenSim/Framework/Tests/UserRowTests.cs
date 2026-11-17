using System;
using System.Data;

using NUnit.Framework;

using LibreMetaverse;

using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Reading a row of the users table (HalcyonGrid/halcyon#129): the table allows NULL in the home columns
    /// and the two URI columns, and the user server threw "Unable to cast DBNull to String" on every login of
    /// an account whose row had them.
    /// </summary>
    [TestFixture]
    public class UserRowTests
    {
        private static readonly string[] NullableColumns =
        {
            "homeRegion", "homeLocationX", "homeLocationY", "homeLocationZ", "homeLookAtX", "homeLookAtY", "homeLookAtZ",
            "userInventoryURI", "userAssetURI", "profileAboutText", "profileFirstText", "profileImage", "profileFirstImage",
            "webLoginKey", "email", "profileURL", "passwordHash2", "passwordScheme", "passwordMarker",
        };

        private static IDataReader Row(Action<DataRow> fill)
        {
            var table = new DataTable();
            foreach (var name in new[]
            {
                "UUID", "username", "lastname", "passwordHash", "passwordSalt", "homeRegion", "homeLocationX", "homeLocationY",
                "homeLocationZ", "homeLookAtX", "homeLookAtY", "homeLookAtZ", "created", "lastLogin", "userInventoryURI",
                "userAssetURI", "profileAboutText", "profileFirstText", "profileImage", "profileFirstImage", "webLoginKey",
                "homeRegionID", "userFlags", "godLevel", "customType", "partner", "email", "profileURL", "passwordHash2",
                "passwordScheme", "passwordMarker",
            })
            {
                table.Columns.Add(name, typeof(object));
            }

            var row = table.NewRow();
            row["UUID"] = "11111111-2222-3333-4444-555555555555";
            row["username"] = "Test";
            row["lastname"] = "Person";
            row["passwordHash"] = "x";
            row["passwordSalt"] = "";
            row["created"] = 1;
            row["lastLogin"] = 2;
            row["homeRegionID"] = "00000000-0000-0000-0000-000000000000";
            row["userFlags"] = 0;
            row["godLevel"] = 0;
            row["customType"] = "";
            row["partner"] = "00000000-0000-0000-0000-000000000000";
            foreach (var name in NullableColumns)
            {
                row[name] = DBNull.Value;
            }
            fill(row);
            table.Rows.Add(row);
            return table.CreateDataReader();
        }

        [Test]
        public void ARowWithNullHomeAndUriColumnsReads()
        {
            using var reader = Row(_ => { });

            var profile = MySQLUserData.readUserRow(reader);

            Assert.That(profile, Is.Not.Null);
            Assert.That(profile.FirstName, Is.EqualTo("Test"));
            Assert.That(profile.UserInventoryURI, Is.Empty);
            Assert.That(profile.UserAssetURI, Is.Empty);
            Assert.That(profile.HomeRegion, Is.EqualTo(0UL));
            Assert.That(profile.HomeLocation, Is.EqualTo(Vector3.Zero));
            Assert.That(profile.HomeLookAt, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void ARowWithTheColumnsSetKeepsThem()
        {
            using var reader = Row(r =>
            {
                r["homeRegion"] = 1099511628032UL;
                r["homeLocationX"] = 12.5f;
                r["homeLocationY"] = 3f;
                r["homeLocationZ"] = 40f;
                r["homeLookAtX"] = 1f;
                r["userInventoryURI"] = "http://inventory.example.org/";
                r["userAssetURI"] = "http://assets.example.org/";
            });

            var profile = MySQLUserData.readUserRow(reader);

            Assert.That(profile.UserInventoryURI, Is.EqualTo("http://inventory.example.org/"));
            Assert.That(profile.UserAssetURI, Is.EqualTo("http://assets.example.org/"));
            Assert.That(profile.HomeRegion, Is.EqualTo(1099511628032UL));
            Assert.That(profile.HomeLocation, Is.EqualTo(new Vector3(12.5f, 3f, 40f)));
            Assert.That(profile.HomeLookAt, Is.EqualTo(new Vector3(1f, 0f, 0f)));
        }
    }
}
