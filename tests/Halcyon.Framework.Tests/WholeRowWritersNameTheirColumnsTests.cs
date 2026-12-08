// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The writers of a whole row in the core database name their columns (handoff brief 123 item G4, ADR 0047). Each used to be a <c>REPLACE INTO</c>, which deletes the row and inserts it again:
    /// a column the statement did not name went back to its default, and a column a later minor added would have too, so a table with such a writer could not gain one. Each is now
    /// <c>INSERT INTO t (columns) VALUES (...) ON DUPLICATE KEY UPDATE column = VALUES(column), ...</c>. These tests take the statements apart without a server and check, for each: it names every
    /// column its table has in the schema dump (but for the ones listed as not written, and why), it updates every column it names but the key, and it writes each column the value the REPLACE it
    /// replaces wrote (the 10.0 statements are kept below, as they were). What the database does with the rows is tested in <c>NamedColumnWritersTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class WholeRowWritersNameTheirColumnsTests
    {
        private const string Core = "halcyon-core-base.sql";

        private static readonly string AppearanceInsert =
            "avatarappearance (owner, serial, visual_params, texture, avatar_height, " +
            "body_item, body_asset, skin_item, skin_asset, hair_item, hair_asset, eyes_item, eyes_asset, " +
            "shirt_item, shirt_asset, pants_item, pants_asset, shoes_item, shoes_asset, socks_item, socks_asset, " +
            "jacket_item, jacket_asset, gloves_item, gloves_asset, undershirt_item, undershirt_asset, underpants_item, underpants_asset, " +
            "skirt_item, skirt_asset, alpha_item, alpha_asset, tattoo_item, tattoo_asset, physics_item, physics_asset) values (" +
            "?owner, ?serial, ?visual_params, ?texture, ?avatar_height, " +
            "?body_item, ?body_asset, ?skin_item, ?skin_asset, ?hair_item, ?hair_asset, ?eyes_item, ?eyes_asset, " +
            "?shirt_item, ?shirt_asset, ?pants_item, ?pants_asset, ?shoes_item, ?shoes_asset, ?socks_item, ?socks_asset, " +
            "?jacket_item, ?jacket_asset, ?gloves_item, ?gloves_asset, ?undershirt_item, ?undershirt_asset, ?underpants_item, ?underpants_asset, " +
            "?skirt_item, ?skirt_asset, ?alpha_item, ?alpha_asset, ?tattoo_item, ?tattoo_asset, ?physics_item, ?physics_asset)";

        private static readonly string BotAppearanceInsert =
            "botappearance (owner, outfitName, lastUsed, serial, visual_params, texture, avatar_height, " +
            "body_item, body_asset, skin_item, skin_asset, hair_item, hair_asset, eyes_item, eyes_asset, " +
            "shirt_item, shirt_asset, pants_item, pants_asset, shoes_item, shoes_asset, socks_item, socks_asset, " +
            "jacket_item, jacket_asset, gloves_item, gloves_asset, undershirt_item, undershirt_asset, underpants_item, underpants_asset, " +
            "skirt_item, skirt_asset, alpha_item, alpha_asset, tattoo_item, tattoo_asset, physics_item, physics_asset) values (" +
            "?owner, ?outfitName, ?lastUsed, ?serial, ?visual_params, ?texture, ?avatar_height, " +
            "?body_item, ?body_asset, ?skin_item, ?skin_asset, ?hair_item, ?hair_asset, ?eyes_item, ?eyes_asset, " +
            "?shirt_item, ?shirt_asset, ?pants_item, ?pants_asset, ?shoes_item, ?shoes_asset, ?socks_item, ?socks_asset, " +
            "?jacket_item, ?jacket_asset, ?gloves_item, ?gloves_asset, ?undershirt_item, ?undershirt_asset, ?underpants_item, ?underpants_asset, " +
            "?skirt_item, ?skirt_asset, ?alpha_item, ?alpha_asset, ?tattoo_item, ?tattoo_asset, ?physics_item, ?physics_asset)";

        private static MySQLEstateStore EstateStore()
        {
            MySQLEstateStore store = new MySQLEstateStore();
            store.Initialize("Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none");   // never opened: it only reads the settings class
            return store;
        }

        private static IEnumerable<TestCaseData> Writers()
        {
            IReadOnlyList<string> estate = EstateStore().Columns;
            string[] none = new string[0];

            // regions: ScopeID, sizeX and sizeY are the columns of the table's later revisions that no code of Halcyon sets or reads; a REPLACE put them back to their defaults, nothing sets them to anything else.
            yield return new TestCaseData("regions", MySQLGridData.UpsertRegionSql, "regions", new[] { "uuid" }, new[] { "ScopeID", "sizeX", "sizeY" },
                "REPLACE INTO regions (regionHandle, regionName, uuid, regionRecvKey, regionSecret, regionSendKey, regionDataURI, " +
                "serverIP, serverPort, locX, locY, locZ, eastOverrideHandle, westOverrideHandle, southOverrideHandle, northOverrideHandle, regionAssetURI, regionAssetRecvKey, " +
                "regionAssetSendKey, regionUserURI, regionUserRecvKey, regionUserSendKey, regionMapTexture, serverHttpPort, serverRemotingPort, owner_uuid, originUUID, access, product, outside_ip, serverURI) VALUES " +
                "(?regionHandle, ?regionName, ?uuid, ?regionRecvKey, ?regionSecret, ?regionSendKey, ?regionDataURI, " +
                "?serverIP, ?serverPort, ?locX, ?locY, ?locZ, ?eastOverrideHandle, ?westOverrideHandle, ?southOverrideHandle, ?northOverrideHandle, ?regionAssetURI, ?regionAssetRecvKey, " +
                "?regionAssetSendKey, ?regionUserURI, ?regionUserRecvKey, ?regionUserSendKey, ?regionMapTexture, ?serverHttpPort, ?serverRemotingPort, ?owner_uuid, ?originUUID, ?access, ?product, ?outside_ip, ?serverURI);")
                .SetName("regions");

            yield return new TestCaseData("agents", MySQLUserData.UpsertAgentSql, "agents", new[] { "UUID" }, none,
                "REPLACE INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos, currentLookAt) VALUES " +
                "(?UUID, ?sessionID, ?secureSessionID, ?agentIP, ?agentPort, ?agentOnline, ?loginTime, ?logoutTime, ?currentRegion, ?currentHandle, ?currentPos, ?currentLookAt);")
                .SetName("agents");

            // LoginHistory: logout_time was not named, and a REPLACE put it back to NULL; the upsert names it and writes NULL, so a session written as logged in again is not logged out.
            yield return new TestCaseData("LoginHistory", MySQLUserData.UpsertLoginHistorySql, "LoginHistory", new[] { "session_id" }, none,
                "REPLACE INTO LoginHistory(session_id, user_id, login_time, logout_time, session_ip, last_region) VALUES(?sessionId, ?userId, ?loginTime, NULL, ?sessionIp, ?lastRegion)")
                .SetName("LoginHistory");

            yield return new TestCaseData("avatarappearance", MySQLUserData.UpsertAppearanceSql, "avatarappearance", new[] { "owner" }, none, "REPLACE INTO " + AppearanceInsert)
                .SetName("avatarappearance");

            yield return new TestCaseData("botappearance", MySQLUserData.UpsertBotAppearanceSql, "botappearance", new[] { "owner", "outfitName" }, none, "REPLACE INTO " + BotAppearanceInsert)
                .SetName("botappearance");

            yield return new TestCaseData("cachedbakedtextures", MySQLUserData.UpsertCachedBakedTexturesSql(1), "cachedbakedtextures", new[] { "cache" }, none,
                "REPLACE INTO cachedbakedtextures (cache, texture) values (?cache1, ?texture1)")
                .SetName("cachedbakedtextures");

            yield return new TestCaseData("estate_settings", MySQLEstateStore.UpsertEstateSettingsSql(estate), "estate_settings", new[] { "EstateID" }, none,
                "replace into estate_settings (" + string.Join(",", estate) + ") values ( ?" + string.Join(", ?", estate) + ")")
                .SetName("estate_settings");

            yield return new TestCaseData("telehubs", MySQLEstateStore.UpsertTelehubSql, "telehubs", new[] { "RegionID" }, none,
                "REPLACE into telehubs (RegionID, TelehubLoc, TelehubRot, ObjectUUID, Spawns, Name) VALUES (?RegionID, ?TelehubLoc, ?TelehubRot, ?ObjectUUID, ?Spawns, ?Name)")
                .SetName("telehubs");

            yield return new TestCaseData("inventoryitems", MysqlStorageImpl.UpsertItemSql, "inventoryitems", new[] { "inventoryID" }, none,
                "REPLACE INTO inventoryitems (inventoryID, assetID, assetType, parentFolderID, avatarID, inventoryName"
                    + ", inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType"
                    + ", creatorID, inventoryBasePermissions, inventoryEveryOnePermissions, inventoryGroupPermissions, salePrice, saleType"
                    + ", creationDate, groupID, groupOwned, flags) VALUES "
                    + "(?inventoryID, ?assetID, ?assetType, ?parentFolderID, ?avatarID, ?inventoryName, ?inventoryDescription"
                    + ", ?inventoryNextPermissions, ?inventoryCurrentPermissions, ?invType, ?creatorID"
                    + ", ?inventoryBasePermissions, ?inventoryEveryOnePermissions, ?inventoryGroupPermissions, ?salePrice, ?saleType, ?creationDate"
                    + ", ?groupID, ?groupOwned, ?flags)")
                .SetName("inventoryitems");
        }

        [TestCaseSource(nameof(Writers))]
        public void EachWriterNamesEveryColumnItWritesAndWritesWhatItsReplaceWrote(string name, string sql, string table, string[] keys, string[] unwritten, string old)
        {
            List<string> problems = WholeRowStatementText.Problems(sql, Core, table, keys, unwritten, old);

            Assert.That(problems, Is.Empty, name + ": " + sql);
        }

        [Test]
        public void TheBakedTexturesOfOneRequestAreOneRowEachAndACacheIdAlreadyThereTakesTheNewTexture()
        {
            string sql = MySQLUserData.UpsertCachedBakedTexturesSql(3);

            Assert.That(sql, Is.EqualTo("INSERT INTO cachedbakedtextures (cache, texture) VALUES (?cache1, ?texture1), (?cache2, ?texture2), (?cache3, ?texture3) ON DUPLICATE KEY UPDATE texture = VALUES(texture)"));
        }

        [Test]
        public void TheColumnsOfTheEstateStatementAreTheFieldsOfTheSettingsClassAndAllOfTheTable()
        {
            IReadOnlyList<string> estate = EstateStore().Columns;

            Assert.That(estate, Is.EquivalentTo(WholeRowStatementText.ColumnsOf(Core, "estate_settings")).IgnoreCase,
                "a field added to EstateSettings is a column the upsert writes, and a column added to the table is a field to add");
        }

        [Test]
        public void ASessionWrittenAsLoggedInAgainIsNotLoggedOut()
        {
            Assert.That(MySQLUserData.UpsertLoginHistorySql, Does.Contain("VALUES (?sessionId, ?userId, ?loginTime, NULL, ?sessionIp, ?lastRegion)"));
            Assert.That(MySQLUserData.UpsertLoginHistorySql, Does.Contain("logout_time = VALUES(logout_time)"));
        }
    }
}
