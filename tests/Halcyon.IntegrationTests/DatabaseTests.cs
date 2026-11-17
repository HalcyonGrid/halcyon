/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using LibreMetaverse;
using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.SimpleDB;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    [TestFixture]
    public class DatabaseTests
    {
        [Test]
        public void BaseSchemasLoadOnCurrentMySql()
        {
            Assert.That(HalcyonDatabase.CountTables(HalcyonDatabase.CoreDatabase), Is.GreaterThanOrEqualTo(40));
            Assert.That(HalcyonDatabase.CountTables(HalcyonDatabase.RegionDatabase), Is.GreaterThanOrEqualTo(9));
        }

        [Test]
        public void SimpleDbReturnsNumbersAndNullsAsStrings()
        {
            // COUNT(*) is a bigint and SUM() a decimal; MySqlConnector's GetString throws on both, which
            // took every economy balance and transfer down.
            var factory = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString);
            using (ISimpleDB db = factory.GetConnection())
            {
                List<Dictionary<string, string>> rows = db.QueryWithResults(
                    "SELECT COUNT(*) AS n, CAST(-5 AS SIGNED) AS signed_value, SUM(2.5) AS total, 'x' AS text, NULL AS nothing FROM users WHERE 1 = 0 " +
                    "UNION ALL SELECT 3, -5, 7, 'x', NULL");

                Assert.That(rows, Has.Count.EqualTo(2));
                Assert.That(rows[0]["n"], Is.EqualTo("0"));
                Assert.That(rows[1]["n"], Is.EqualTo("3"));
                Assert.That(rows[1]["signed_value"], Is.EqualTo("-5"));
                Assert.That(rows[1]["text"], Is.EqualTo("x"));
                Assert.That(rows[1]["nothing"], Is.Null);
                Assert.That(rows[0]["total"], Is.Null, "SUM over no rows is NULL");
            }
        }

        [Test]
        public void UserProfileRoundTripsThroughMySql()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);

            UserProfileData profile = new UserProfileData();
            profile.ID = UUID.Random();
            profile.FirstName = "Integration";
            profile.SurName = "Tester" + profile.ID.ToString().Substring(0, 8);
            profile.PasswordHash = "hash";
            profile.PasswordSalt = "salt";
            profile.HomeRegionX = 1000;
            profile.HomeRegionY = 1000;
            profile.HomeLocation = new Vector3(128f, 128f, 30f);
            profile.HomeLookAt = new Vector3(1f, 0f, 0f);
            profile.Created = 1700000000;

            users.AddNewUserProfile(profile);

            UserProfileData byId = users.GetUserByUUID(profile.ID);
            UserProfileData byName = users.GetUserByName(profile.FirstName, profile.SurName);

            Assert.That(byId, Is.Not.Null);
            Assert.That(byName, Is.Not.Null);
            Assert.That(byName.ID, Is.EqualTo(profile.ID));
            Assert.That(byId.SurName, Is.EqualTo(profile.SurName));
            Assert.That(byId.HomeLocation, Is.EqualTo(profile.HomeLocation));
        }

        [Test]
        public void ABotOutfitKeepsWhereEachAttachmentComesFromAndItsName()
        {
            // Brief 23 item 6: botattachments has a source (the owner's inventory, or the asset of a prim's item) and a name.
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UUID owner = UUID.Random();
            UUID primItem = UUID.Random(), primAsset = UUID.Random(), inventoryItem = UUID.Random();

            var outfit = new AvatarAppearance(owner);
            outfit.SetAttachments(new List<AvatarAttachment>
            {
                new AvatarAttachment(2, inventoryItem, UUID.Random()),
                new AvatarAttachment(6, primItem, primAsset) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings, large" },
            });
            users.AddOrUpdateBotOutfit(owner, "Guard", outfit, int.MaxValue);

            AvatarAppearance read = users.GetBotOutfit(owner, "Guard");

            Assert.That(read, Is.Not.Null);
            var attachments = read.GetAttachments().OrderBy(a => a.AttachPoint).ToList();
            Assert.That(attachments, Has.Count.EqualTo(2));
            Assert.That(attachments[0].ItemID, Is.EqualTo(inventoryItem));
            Assert.That(attachments[0].Source, Is.EqualTo(AvatarAttachment.SourceOwnerInventory));
            Assert.That(attachments[0].Name, Is.EqualTo(string.Empty));
            Assert.That(attachments[1].ItemID, Is.EqualTo(primItem));
            Assert.That(attachments[1].AssetID, Is.EqualTo(primAsset));
            Assert.That(attachments[1].Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(attachments[1].Name, Is.EqualTo("Wings, large"));

            // saving again replaces the rows, and removing the outfit removes them
            outfit.SetAttachments(new List<AvatarAttachment> { new AvatarAttachment(6, primItem, primAsset) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" } });
            users.AddOrUpdateBotOutfit(owner, "Guard", outfit, int.MaxValue);
            Assert.That(users.GetBotOutfit(owner, "Guard").GetAttachments().Single().Name, Is.EqualTo("Wings"));

            users.RemoveBotOutfit(owner, "Guard");
            Assert.That(users.GetBotOutfit(owner, "Guard"), Is.Null);
            Assert.That(users.GetBotAttachments(owner, "Guard"), Is.Empty);
        }
    }
}
