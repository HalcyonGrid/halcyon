// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The writers of a whole row name their columns (handoff brief 123 item G4, ADR 0047 point 2), against MySQL. A <c>REPLACE INTO</c> deletes the row and inserts it again, so a column the statement
    /// does not name goes back to its default; the upserts that replace them change the columns they name and nothing else of a row that exists. The proof for each table is the one ADR 0047 gives for
    /// a later minor: the table gains a column (<c>G4Column</c>, defaulted to 7), the row that exists is given another value in it, the store writes the row again with a change, and the
    /// change is stored and the column is as it was. A row that does not exist is written whole, the column at its default. The columns are dropped again afterwards. Run by
    /// <c>mise run test:integration</c>, filter <c>NamedColumnWriters</c>. The unit tests (<c>WholeRowWritersNameTheirColumnsTests</c>) check the statements' text against the schema without a server.
    /// </summary>
    [TestFixture]
    public class NamedColumnWritersTests
    {
        private const string Extra = "G4Column";

        private static MySQLUserData s_users;
        private static MySQLGridData s_grid;
        private static MySQLEstateStore s_estates;
        private static MySqlInventoryStorage s_inventory;

        [OneTimeSetUp]
        public void OpenTheStores()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
            s_grid = new MySQLGridData();
            s_grid.Initialize(HalcyonDatabase.CoreConnectionString);
            s_estates = new MySQLEstateStore();
            s_estates.Initialize(HalcyonDatabase.CoreConnectionString);
            s_inventory = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
        }

        private static string Scalar(string sql, params (string, object)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    object result = command.ExecuteScalar();
                    return result == null || result is DBNull ? null : Convert.ToString(result);
                }
            }
        }

        private static void Execute(string sql, params (string, object)[] parameters)
        {
            Scalar(sql, parameters);
        }

        /// <summary>Runs <paramref name="body"/> with the table one column wider, as a later minor would make it (the column last, with a default: ADR 0047 point 2), and drops the column again.</summary>
        private static void WithAFutureColumn(string table, Action body)
        {
            Execute("ALTER TABLE `" + table + "` ADD COLUMN `" + Extra + "` int NOT NULL DEFAULT 7");
            try
            {
                body();
            }
            finally
            {
                Execute("ALTER TABLE `" + table + "` DROP COLUMN `" + Extra + "`");
            }
        }

        private static string Column(string table, string column, string keyColumn, string key)
        {
            return Scalar("SELECT `" + column + "` FROM `" + table + "` WHERE `" + keyColumn + "` = @key", ("@key", key));
        }

        private static string Rows(string table, string keyColumn, string key)
        {
            return Scalar("SELECT COUNT(*) FROM `" + table + "` WHERE `" + keyColumn + "` = @key", ("@key", key));
        }

        // ---- inventoryitems ----

        [Test]
        public void AnItemWrittenAgainKeepsAColumnTheWriterDoesNotNameAndANewItemIsWrittenWhole()
        {
            WithAFutureColumn("inventoryitems", () =>
            {
                UUID owner = UUID.Random();
                UUID folder = UUID.Random();
                InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
                {
                    Name = "First name", Description = "first", Folder = folder, CreatorId = owner.ToString(), AssetID = UUID.Random(),
                    AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, BasePermissions = 1, CurrentPermissions = 2, NextPermissions = 3,
                    CreationDate = 1234, SalePrice = 5, Flags = 9,
                };
                s_inventory.CreateItem(item);
                Assert.That(Column("inventoryitems", Extra, "inventoryID", item.ID.ToString()), Is.EqualTo("7"), "a new row is written whole and the column the writer does not name is at its default");
                Execute("UPDATE inventoryitems SET `" + Extra + "` = 99 WHERE inventoryID = @id", ("@id", item.ID.ToString()));

                item.Name = "Second name";
                item.SalePrice = 6;
                s_inventory.CreateItem(item);

                Assert.That(Rows("inventoryitems", "inventoryID", item.ID.ToString()), Is.EqualTo("1"));
                Assert.That(Column("inventoryitems", "inventoryName", "inventoryID", item.ID.ToString()), Is.EqualTo("Second name"), "every column it names is written");
                Assert.That(Column("inventoryitems", "salePrice", "inventoryID", item.ID.ToString()), Is.EqualTo("6"));
                Assert.That(Column("inventoryitems", "flags", "inventoryID", item.ID.ToString()), Is.EqualTo("9"));
                Assert.That(Column("inventoryitems", Extra, "inventoryID", item.ID.ToString()), Is.EqualTo("99"), "and the one it does not name is as it was");
            });
        }

        // ---- regions ----

        private static RegionProfileData Region(string name, string publicUri)
        {
            uint x = 6000 + (uint)(UUID.Random().GetHashCode() & 0xfff);
            return new RegionProfileData
            {
                UUID = UUID.Random(), regionName = name, regionHandle = Utils.UIntsToLong(x * 256, 6000 * 256), regionLocX = x, regionLocY = 6000,
                serverHostName = "sim.example.org", serverPort = 9000, httpPort = 9000, regionSendKey = "send", regionRecvKey = "recv", regionSecret = "secret",
                owner_uuid = UUID.Random(), maturity = 1, PublicUri = publicUri, OutsideIP = "203.0.113.5",
            };
        }

        [Test]
        public void ARegionRegisteringAgainKeepsAColumnTheWriterDoesNotNameAndClearsWhatItNames()
        {
            WithAFutureColumn("regions", () =>
            {
                RegionProfileData region = Region("Named columns " + UUID.Random().ToString().Substring(0, 8), "https://public.example.org");
                string id = region.UUID.ToString();
                Assert.That(s_grid.AddProfile(region), Is.EqualTo(DataResponse.RESPONSE_OK));
                Assert.That(Column("regions", Extra, "uuid", id), Is.EqualTo("7"));
                Assert.That(Column("regions", "serverURI", "uuid", id), Is.Not.Null);
                Execute("UPDATE regions SET `" + Extra + "` = 99, ScopeID = '11111111-1111-1111-1111-111111111111', sizeX = 512 WHERE uuid = @id", ("@id", id));

                // the region registers again with no public address and no outside address: both are cleared, as the REPLACE cleared them
                region.PublicUri = null;
                region.OutsideIP = null;
                region.serverHostName = "moved.example.org";
                Assert.That(s_grid.AddProfile(region), Is.EqualTo(DataResponse.RESPONSE_OK));

                Assert.That(Rows("regions", "uuid", id), Is.EqualTo("1"));
                Assert.That(Column("regions", "serverIP", "uuid", id), Is.EqualTo("moved.example.org"));
                Assert.That(Column("regions", "serverURI", "uuid", id), Is.Null, "a column it names is written, a null included");
                Assert.That(Column("regions", "outside_ip", "uuid", id), Is.Null);
                Assert.That(Column("regions", Extra, "uuid", id), Is.EqualTo("99"), "a column it does not name is as it was");
                Assert.That(Column("regions", "ScopeID", "uuid", id), Is.EqualTo("11111111-1111-1111-1111-111111111111"), "ScopeID and sizeX, which nothing in Halcyon writes, are no longer put back to their defaults");
                Assert.That(Column("regions", "sizeX", "uuid", id), Is.EqualTo("512"));
                s_grid.DeleteProfile(id);
            });
        }

        // ---- estate_settings and telehubs ----

        [Test]
        public void AnEstateRowWrittenWholeKeepsAColumnTheWriterDoesNotNameAndANewRowHasTheDefault()
        {
            WithAFutureColumn("estate_settings", () =>
            {
                EstateSettings estate = s_estates.LoadEstateSettings(UUID.Random(), "Named columns estate", UUID.Random(), true);
                string id = estate.EstateID.ToString();
                Execute("UPDATE estate_settings SET `" + Extra + "` = 99 WHERE EstateID = @id", ("@id", id));

                // a settings object the store did not hand out: its whole row is written (the other path writes only the columns that changed)
                EstateSettings other = new EstateSettings { EstateID = estate.EstateID, ParentEstateID = estate.ParentEstateID, EstateName = "Written whole", EstateOwner = estate.EstateOwner, PricePerMeter = 12, AbuseEmail = "a@example.org" };
                s_estates.StoreEstateSettings(other, (uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly);

                Assert.That(Rows("estate_settings", "EstateID", id), Is.EqualTo("1"));
                Assert.That(Column("estate_settings", "EstateName", "EstateID", id), Is.EqualTo("Written whole"));
                Assert.That(Column("estate_settings", "PricePerMeter", "EstateID", id), Is.EqualTo("12"));
                Assert.That(Column("estate_settings", Extra, "EstateID", id), Is.EqualTo("99"));

                string created = Scalar("SELECT MAX(EstateID) + 1000 FROM estate_settings");
                EstateSettings fresh = new EstateSettings { EstateID = uint.Parse(created), ParentEstateID = uint.Parse(created), EstateName = "A new row", EstateOwner = UUID.Random(), AbuseEmail = "" };
                try
                {
                    s_estates.StoreEstateSettings(fresh, (uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly);
                    Assert.That(Column("estate_settings", "EstateName", "EstateID", created), Is.EqualTo("A new row"));
                    Assert.That(Column("estate_settings", Extra, "EstateID", created), Is.EqualTo("7"));
                }
                finally
                {
                    Execute("DELETE FROM estate_settings WHERE EstateID = @id", ("@id", created));
                }
            });
        }

        [Test]
        public void ATelehubWrittenAgainKeepsAColumnTheWriterDoesNotName()
        {
            WithAFutureColumn("telehubs", () =>
            {
                Telehub hub = new Telehub { RegionID = UUID.Random(), ObjectUUID = UUID.Random(), Name = "Hub one", TelehubLoc = new Vector3(1, 2, 3), TelehubRot = Quaternion.Identity };
                hub.SpawnPos.Add(new Vector3(4, 5, 6));
                s_estates.AddTelehub(hub);
                string id = hub.RegionID.ToString();
                Assert.That(Column("telehubs", Extra, "RegionID", id), Is.EqualTo("7"));
                Execute("UPDATE telehubs SET `" + Extra + "` = 99 WHERE RegionID = @id", ("@id", id));

                hub.Name = "Hub two";
                hub.TelehubLoc = new Vector3(7, 8, 9);
                s_estates.AddTelehub(hub);

                Assert.That(Rows("telehubs", "RegionID", id), Is.EqualTo("1"));
                Assert.That(s_estates.FindTelehub(hub.RegionID).Name, Is.EqualTo("Hub two"));
                Assert.That(s_estates.FindTelehub(hub.RegionID).TelehubLoc, Is.EqualTo(new Vector3(7, 8, 9)));
                Assert.That(Column("telehubs", Extra, "RegionID", id), Is.EqualTo("99"));
            });
        }

        // ---- agents and LoginHistory ----

        [Test]
        public void AnAgentRowWrittenAgainKeepsAColumnTheWriterDoesNotNameAndALoginHistoryRowIsNotLoggedOutByIt()
        {
            WithAFutureColumn("agents", () => WithAFutureColumn("LoginHistory", () =>
            {
                UUID user = UUID.Random();
                UUID session = UUID.Random();
                UserAgentData agent = new UserAgentData
                {
                    ProfileID = user, SessionID = session, SecureSessionID = UUID.Random(), AgentIP = "203.0.113.9", AgentPort = 1000, AgentOnline = true,
                    LoginTime = Util.UnixTimeSinceEpoch(), LogoutTime = 0, Region = UUID.Random(), Handle = 256000 * 4294967296UL, Position = new Vector3(1, 2, 3), LookAt = new Vector3(0, 1, 0),
                };
                s_users.AddNewUserAgent(agent);
                Assert.That(Column("agents", Extra, "UUID", user.ToString()), Is.EqualTo("7"));
                Assert.That(Column("LoginHistory", Extra, "session_id", session.ToString()), Is.EqualTo("7"));
                Execute("UPDATE agents SET `" + Extra + "` = 99 WHERE UUID = @id", ("@id", user.ToString()));
                Execute("UPDATE LoginHistory SET `" + Extra + "` = 99, logout_time = NOW() WHERE session_id = @id", ("@id", session.ToString()));

                // the same session written as online again: the agent row takes every new value, the history row is a login that has not ended (as the REPLACE made it), and the new column is untouched in both
                agent.AgentIP = "203.0.113.10";
                agent.Position = new Vector3(9, 8, 7);
                s_users.AddNewUserAgent(agent);

                Assert.That(Rows("agents", "UUID", user.ToString()), Is.EqualTo("1"));
                Assert.That(Column("agents", "agentIP", "UUID", user.ToString()), Is.EqualTo("203.0.113.10"));
                Assert.That(Column("agents", Extra, "UUID", user.ToString()), Is.EqualTo("99"));
                Assert.That(Rows("LoginHistory", "session_id", session.ToString()), Is.EqualTo("1"));
                Assert.That(Column("LoginHistory", "session_ip", "session_id", session.ToString()), Is.EqualTo("203.0.113.10"));
                Assert.That(Column("LoginHistory", "logout_time", "session_id", session.ToString()), Is.Null);
                Assert.That(Column("LoginHistory", Extra, "session_id", session.ToString()), Is.EqualTo("99"));
            }));
        }

        // ---- avatarappearance, botappearance, cachedbakedtextures ----

        [Test]
        public void AnAppearanceRowWrittenAgainKeepsAColumnTheWriterDoesNotName()
        {
            WithAFutureColumn("avatarappearance", () =>
            {
                UUID owner = UUID.Random();
                s_users.UpdateUserAppearance(owner, new AvatarAppearance(owner) { AvatarHeight = 1.5f });
                Assert.That(Column("avatarappearance", Extra, "owner", owner.ToString()), Is.EqualTo("7"));
                Execute("UPDATE avatarappearance SET `" + Extra + "` = 99 WHERE owner = @id", ("@id", owner.ToString()));

                s_users.UpdateUserAppearance(owner, new AvatarAppearance(owner) { AvatarHeight = 1.9f });

                Assert.That(Rows("avatarappearance", "owner", owner.ToString()), Is.EqualTo("1"));
                Assert.That(s_users.GetUserAppearance(owner).AvatarHeight, Is.EqualTo(1.9f));
                Assert.That(Column("avatarappearance", Extra, "owner", owner.ToString()), Is.EqualTo("99"));
            });
        }

        [Test]
        public void ABotOutfitWrittenAgainKeepsAColumnTheWriterDoesNotName()
        {
            WithAFutureColumn("botappearance", () =>
            {
                UUID owner = UUID.Random();
                Assert.That(s_users.AddOrUpdateBotOutfit(owner, "Guard", new AvatarAppearance(owner) { AvatarHeight = 1.5f }, int.MaxValue), Is.EqualTo(BotOutfitStoreResult.Stored));
                Assert.That(Scalar("SELECT `" + Extra + "` FROM botappearance WHERE owner = @id AND outfitName = 'Guard'", ("@id", owner.ToString())), Is.EqualTo("7"));
                Execute("UPDATE botappearance SET `" + Extra + "` = 99 WHERE owner = @id AND outfitName = 'Guard'", ("@id", owner.ToString()));

                Assert.That(s_users.AddOrUpdateBotOutfit(owner, "Guard", new AvatarAppearance(owner) { AvatarHeight = 1.9f }, int.MaxValue), Is.EqualTo(BotOutfitStoreResult.Stored));

                Assert.That(Scalar("SELECT COUNT(*) FROM botappearance WHERE owner = @id", ("@id", owner.ToString())), Is.EqualTo("1"));
                Assert.That(s_users.GetBotOutfit(owner, "Guard").AvatarHeight, Is.EqualTo(1.9f));
                Assert.That(Scalar("SELECT `" + Extra + "` FROM botappearance WHERE owner = @id AND outfitName = 'Guard'", ("@id", owner.ToString())), Is.EqualTo("99"));
            });
        }

        [Test]
        public void ABakedTextureCacheIdWrittenAgainTakesTheNewTextureAndKeepsAColumnTheWriterDoesNotName()
        {
            WithAFutureColumn("cachedbakedtextures", () =>
            {
                UUID cache = UUID.Random();
                UUID other = UUID.Random();
                UUID first = UUID.Random();
                UUID second = UUID.Random();
                s_users.SetCachedBakedTextures(new Dictionary<UUID, UUID> { { cache, first }, { other, UUID.Random() } });
                Assert.That(Column("cachedbakedtextures", Extra, "cache", cache.ToString()), Is.EqualTo("7"));
                Execute("UPDATE cachedbakedtextures SET `" + Extra + "` = 99 WHERE cache = @id", ("@id", cache.ToString()));

                s_users.SetCachedBakedTextures(new Dictionary<UUID, UUID> { { cache, second } });

                Assert.That(Rows("cachedbakedtextures", "cache", cache.ToString()), Is.EqualTo("1"));
                Assert.That(Column("cachedbakedtextures", "texture", "cache", cache.ToString()), Is.EqualTo(second.ToString()));
                Assert.That(Column("cachedbakedtextures", Extra, "cache", cache.ToString()), Is.EqualTo("99"));
                Assert.That(Rows("cachedbakedtextures", "cache", other.ToString()), Is.EqualTo("1"), "a row of the first request that the second does not name is not touched");
            });
        }
    }

    /// <summary>The same proof for the two whole-row writers of the region database: <c>land</c> and <c>regionsettings</c> (see <see cref="NamedColumnWritersTests"/>).</summary>
    [TestFixture]
    public class NamedColumnWritersRegionTests
    {
        private const string Extra = "G4Column";

        private MySQLDataStore m_store;
        private Scene m_scene;
        private UUID m_regionId;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
            m_scene = SceneHelper.CreateFullScene(9004, 1000, 1000);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        private static string Scalar(string sql, params (string, object)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    object result = command.ExecuteScalar();
                    return result == null || result is DBNull ? null : Convert.ToString(result);
                }
            }
        }

        private static void WithAFutureColumn(string table, Action body)
        {
            Scalar("ALTER TABLE `" + table + "` ADD COLUMN `" + Extra + "` int NOT NULL DEFAULT 7");
            try
            {
                body();
            }
            finally
            {
                Scalar("ALTER TABLE `" + table + "` DROP COLUMN `" + Extra + "`");
            }
        }

        [Test]
        public void AParcelWrittenAgainKeepsAColumnTheWriterDoesNotNameAndANewParcelHasTheDefault()
        {
            WithAFutureColumn("land", () =>
            {
                LandObject parcel = new LandObject(UUID.Random(), false, m_scene);
                parcel.landData.GlobalID = UUID.Random();
                parcel.landData.LocalID = 1;
                parcel.landData.Name = "First name";
                parcel.landData.Area = 4096;
                parcel.landData.Bitmap = new byte[512];
                string id = parcel.landData.GlobalID.ToString();

                m_store.StoreLandObject(parcel);
                Assert.That(Scalar("SELECT `" + Extra + "` FROM land WHERE UUID = @id", ("@id", id)), Is.EqualTo("7"), "a new row is written whole and the column the writer does not name is at its default");
                Scalar("UPDATE land SET `" + Extra + "` = 99 WHERE UUID = @id", ("@id", id));

                parcel.landData.Name = "Second name";
                parcel.landData.SalePrice = 77;
                m_store.StoreLandObject(parcel);

                Assert.That(Scalar("SELECT COUNT(*) FROM land WHERE UUID = @id", ("@id", id)), Is.EqualTo("1"));
                LandData back = m_store.LoadLandObjects(m_regionId).Single(l => l.GlobalID == parcel.landData.GlobalID);
                Assert.That(back.Name, Is.EqualTo("Second name"), "every column it names is written");
                Assert.That(back.SalePrice, Is.EqualTo(77));
                Assert.That(Scalar("SELECT `" + Extra + "` FROM land WHERE UUID = @id", ("@id", id)), Is.EqualTo("99"), "and the one it does not name is as it was");
            });
        }

        [Test]
        public void TheSettingsOfARegionWrittenAgainKeepAColumnTheWriterDoesNotName()
        {
            WithAFutureColumn("regionsettings", () =>
            {
                RegionSettings settings = m_store.LoadRegionSettings(m_regionId);   // a region with no row is given one, written whole
                string id = m_regionId.ToString();
                Assert.That(Scalar("SELECT `" + Extra + "` FROM regionsettings WHERE regionUUID = @id", ("@id", id)), Is.EqualTo("7"));
                Scalar("UPDATE regionsettings SET `" + Extra + "` = 99 WHERE regionUUID = @id", ("@id", id));

                settings.WaterHeight = 31.5;
                settings.BlockTerraform = true;
                settings.Sandbox = true;
                m_store.StoreRegionSettings(settings);

                Assert.That(Scalar("SELECT COUNT(*) FROM regionsettings WHERE regionUUID = @id", ("@id", id)), Is.EqualTo("1"));
                RegionSettings back = m_store.LoadRegionSettings(m_regionId);
                Assert.That(back.WaterHeight, Is.EqualTo(31.5).Within(0.001));
                Assert.That(back.BlockTerraform, Is.True);
                Assert.That(back.Sandbox, Is.True);
                Assert.That(Scalar("SELECT `" + Extra + "` FROM regionsettings WHERE regionUUID = @id", ("@id", id)), Is.EqualTo("99"));
            });
        }
    }
}
