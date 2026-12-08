// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Tests;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The writers of a whole row in the region database name their columns (handoff brief 123 item G4, ADR 0047): <c>land</c> and <c>regionsettings</c> were <c>replace into</c>, which deletes the row
    /// and inserts it again (a column the statement did not name, or one a later minor adds, went back to its default). Each is now an insert with <c>ON DUPLICATE KEY UPDATE</c>. The statements are
    /// taken apart without a server: each names every column of its table in the schema dump, updates every one but the key, and writes each the value the 10.0 statement (kept below as it was)
    /// wrote. What the database does with the rows is tested in <c>NamedColumnWritersTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class RegionWholeRowWritersNameTheirColumnsTests
    {
        private const string Rdb = "halcyon-rdb-base.sql";

        private static IEnumerable<TestCaseData> Writers()
        {
            yield return new TestCaseData(MySQLDataStore.UpsertLandSql, "land", new[] { "UUID" },
                "replace into land (UUID, RegionUUID, " +
                "LocalLandID, Bitmap, Name, Description, " +
                "OwnerUUID, IsGroupOwned, Area, AuctionID, " +
                "Category, ClaimDate, ClaimPrice, GroupUUID, " +
                "SalePrice, LandStatus, LandFlags, LandingType, " +
                "MediaAutoScale, MediaTextureUUID, MediaURL, " +
                "MusicURL, PassHours, PassPrice, SnapshotUUID, " +
                "UserLocationX, UserLocationY, UserLocationZ, " +
                "UserLookAtX, UserLookAtY, UserLookAtZ, " +
                "AuthbuyerID, OtherCleanTime, Dwell) values (" +
                "?UUID, ?RegionUUID, " +
                "?LocalLandID, ?Bitmap, ?Name, ?Description, " +
                "?OwnerUUID, ?IsGroupOwned, ?Area, ?AuctionID, " +
                "?Category, ?ClaimDate, ?ClaimPrice, ?GroupUUID, " +
                "?SalePrice, ?LandStatus, ?LandFlags, ?LandingType, " +
                "?MediaAutoScale, ?MediaTextureUUID, ?MediaURL, " +
                "?MusicURL, ?PassHours, ?PassPrice, ?SnapshotUUID, " +
                "?UserLocationX, ?UserLocationY, ?UserLocationZ, " +
                "?UserLookAtX, ?UserLookAtY, ?UserLookAtZ, " +
                "?AuthbuyerID, ?OtherCleanTime, ?Dwell)").SetName("land");

            yield return new TestCaseData(MySQLDataStore.UpsertRegionSettingsSql, "regionsettings", new[] { "regionUUID" },
                "replace into regionsettings (regionUUID, " +
                "block_terraform, block_fly, allow_damage, " +
                "restrict_pushing, allow_land_resell, " +
                "allow_land_join_divide, block_show_in_search, " +
                "agent_limit, object_bonus, maturity, " +
                "disable_scripts, disable_collisions, " +
                "disable_physics, terrain_texture_1, " +
                "terrain_texture_2, terrain_texture_3, " +
                "terrain_texture_4, elevation_1_nw, " +
                "elevation_2_nw, elevation_1_ne, " +
                "elevation_2_ne, elevation_1_se, " +
                "elevation_2_se, elevation_1_sw, " +
                "elevation_2_sw, water_height, " +
                "terrain_raise_limit, terrain_lower_limit, " +
                "use_estate_sun, fixed_sun, sun_position, " +
                "covenant, Sandbox, sunvectorx, sunvectory, " +
                "sunvectorz, covenantTimeStamp) values ( ?RegionUUID, ?BlockTerraform, " +
                "?BlockFly, ?AllowDamage, ?RestrictPushing, " +
                "?AllowLandResell, ?AllowLandJoinDivide, " +
                "?BlockShowInSearch, ?AgentLimit, ?ObjectBonus, " +
                "?Maturity, ?DisableScripts, ?DisableCollisions, " +
                "?DisablePhysics, ?TerrainTexture1, " +
                "?TerrainTexture2, ?TerrainTexture3, " +
                "?TerrainTexture4, ?Elevation1NW, ?Elevation2NW, " +
                "?Elevation1NE, ?Elevation2NE, ?Elevation1SE, " +
                "?Elevation2SE, ?Elevation1SW, ?Elevation2SW, " +
                "?WaterHeight, ?TerrainRaiseLimit, " +
                "?TerrainLowerLimit, ?UseEstateSun, ?FixedSun, " +
                "?SunPosition, ?Covenant, ?Sandbox, " +
                "?SunVectorX, ?SunVectorY, ?SunVectorZ, ?CovenantTimeStamp)").SetName("regionsettings");
        }

        [TestCaseSource(nameof(Writers))]
        public void EachWriterNamesEveryColumnItWritesAndWritesWhatItsReplaceWrote(string sql, string table, string[] keys, string old)
        {
            List<string> problems = WholeRowStatementText.Problems(sql, Rdb, table, keys, new string[0], old);

            Assert.That(problems, Is.Empty, table + ": " + sql);
        }
    }
}
