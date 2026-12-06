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

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>Estate settings and their lists survive a store and a load.</summary>
    [TestFixture]
    public class EstateStoreTests
    {
        private MySQLEstateStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLEstateStore();
            // The estate tables are in the core database, with users and the grid.
            m_store.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        [Test]
        public void EstateSettingsAndListsRoundTrip()
        {
            UUID regionId = UUID.Random();
            UUID owner = UUID.Random();

            EstateSettings estate = m_store.LoadEstateSettings(regionId, "Estate test region", owner, true);
            Assert.That(estate, Is.Not.Null, "Loading with writable = true creates the estate");

            UUID manager = UUID.Random();
            UUID allowed = UUID.Random();
            UUID banned = UUID.Random();
            UUID group = UUID.Random();

            estate.EstateName = "Round trip estate";
            estate.PricePerMeter = 5;
            estate.PublicAccess = false;
            estate.AllowVoice = true;
            estate.AddEstateManager(manager);
            estate.AddAccess(allowed);
            estate.AddGroup(group);
            estate.AddBan(new EstateBan { BannedUserID = banned });

            m_store.StoreEstateSettings(estate,
                (uint)(EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly
                       | EstateSettings.EstateSaveOptions.EstateSaveManagers
                       | EstateSettings.EstateSaveOptions.EstateSaveUsers
                       | EstateSettings.EstateSaveOptions.EstateSaveGroups
                       | EstateSettings.EstateSaveOptions.EstateSaveBans));

            EstateSettings back = m_store.LoadEstateSettings(regionId);

            Assert.That(back, Is.Not.Null);
            Assert.That(back.EstateID, Is.EqualTo(estate.EstateID));
            Assert.That(back.EstateName, Is.EqualTo("Round trip estate"));
            Assert.That(back.EstateOwner, Is.EqualTo(owner));
            Assert.That(back.PricePerMeter, Is.EqualTo(5));
            Assert.That(back.PublicAccess, Is.False);
            Assert.That(back.AllowVoice, Is.True);
            Assert.That(back.EstateManagers, Does.Contain(manager));
            Assert.That(back.EstateAccess, Does.Contain(allowed));
            Assert.That(back.EstateGroups, Does.Contain(group));
            Assert.That(back.EstateBans.Select(b => b.BannedUserID), Does.Contain(banned));
            Assert.That(m_store.GetEstateRegions(estate.EstateID), Does.Contain(regionId));
        }

        /// <summary>
        /// ADR 0047: a later minor may add a defaulted column to a table. The estate map insert names its columns, so a region that is
        /// given its first estate still lands in the map when the table has one more (the insert used to be <c>values (a, b)</c>, which
        /// fails on three columns, and the failure is only logged).
        /// </summary>
        [Test]
        public void ARegionIsPlacedInTheEstateMapWhenALaterMinorHasAddedAColumnToIt()
        {
            RunSql("ALTER TABLE estate_map ADD COLUMN `FutureColumn` int(11) NOT NULL DEFAULT 7");
            try
            {
                UUID regionId = UUID.Random();
                EstateSettings estate = m_store.LoadEstateSettings(regionId, "Wider map estate", UUID.Random(), true);

                Assert.That(m_store.RegionKnown(regionId.Guid), Is.True, "it has a place in the estate map");
                Assert.That(m_store.GetEstateRegions(estate.EstateID), Does.Contain(regionId));
                Assert.That(m_store.LoadEstateSettings(regionId).EstateID, Is.EqualTo(estate.EstateID));
            }
            finally
            {
                RunSql("ALTER TABLE estate_map DROP COLUMN `FutureColumn`");
            }
        }

        private static void RunSql(string sql)
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        // ---- the admin API's reads and writes (ADR 0037, brief 43 stage 3) ----

        [Test]
        public void TheAdminReadsListAndShowAnEstateWithItsManagersAndRegions()
        {
            UUID regionId = UUID.Random();
            UUID owner = UUID.Random();
            EstateSettings estate = m_store.LoadEstateSettings(regionId, "Admin read estate", owner, true);
            UUID manager = UUID.Random();
            estate.AddEstateManager(manager);
            m_store.StoreEstateSettings(estate, (uint)(EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly | EstateSettings.EstateSaveOptions.EstateSaveManagers));

            EstateDetail detail = m_store.FindEstate(estate.EstateID);

            Assert.That(detail, Is.Not.Null);
            Assert.That((detail.Id, detail.Name, detail.Owner), Is.EqualTo((estate.EstateID, "Admin read estate", owner.Guid)));
            Assert.That(detail.Managers, Is.EqualTo(new[] { manager.Guid }));
            Assert.That(detail.Regions, Is.EqualTo(new[] { regionId.Guid }));
            Assert.That(m_store.FindEstate(uint.MaxValue), Is.Null);

            // The shared test database holds other tests' estates: page until this one is found.
            EstateSummary found = null;
            for (int skip = 0; found == null && skip < 100000; skip += 200)
            {
                IReadOnlyList<EstateSummary> page = m_store.ListEstates(skip, 200);
                Assert.That(page.Select(e => e.Id), Is.Ordered);
                found = page.FirstOrDefault(e => e.Id == estate.EstateID);
                if (page.Count < 200)
                    break;
            }

            Assert.That(found, Is.Not.Null, "the estate is in the list");
            Assert.That((found.Name, found.Owner, found.Regions), Is.EqualTo(("Admin read estate", owner.Guid, 1)));
        }

        [Test]
        public void AssigningARegionReplacesItsPlaceInTheMapAndNeverWritesAnEstateThatIsNotThere()
        {
            UUID regionId = UUID.Random();
            EstateSettings first = m_store.LoadEstateSettings(regionId, "First estate", UUID.Random(), true);
            EstateSettings second = m_store.LoadEstateSettings(UUID.Random(), "Second estate", UUID.Random(), true);

            Assert.That(m_store.RegionKnown(regionId.Guid), Is.True, "it has a place in the estate map");
            Assert.That(m_store.RegionKnown(Guid.NewGuid()), Is.False);

            EstateAssignment moved = m_store.AssignRegion(regionId.Guid, second.EstateID);

            Assert.That((moved.EstateFound, moved.Previous), Is.EqualTo((true, (uint?)first.EstateID)));
            Assert.That(m_store.GetEstateRegions(second.EstateID), Does.Contain(regionId));
            Assert.That(m_store.GetEstateRegions(first.EstateID), Does.Not.Contain(regionId));
            Assert.That(m_store.AssignRegion(regionId.Guid, second.EstateID).Previous, Is.EqualTo(second.EstateID), "again: already there");

            Guid stranger = Guid.NewGuid();
            EstateAssignment none = m_store.AssignRegion(stranger, uint.MaxValue);
            Assert.That(none.EstateFound, Is.False);
            Assert.That(m_store.RegionKnown(stranger), Is.False, "nothing was written for an estate that is not there");
        }

        [Test]
        public void TheOwnerAndTheManagersAreWrittenOneColumnOrOneListAtATimeAndLeaveTheRestOfTheEstateAlone()
        {
            UUID regionId = UUID.Random();
            EstateSettings estate = m_store.LoadEstateSettings(regionId, "Write estate", UUID.Random(), true);
            estate.PricePerMeter = 42;
            UUID allowed = UUID.Random();
            estate.AddAccess(allowed);
            m_store.StoreEstateSettings(estate, (uint)(EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly | EstateSettings.EstateSaveOptions.EstateSaveUsers));
            Guid newOwner = Guid.NewGuid();
            Guid m1 = Guid.NewGuid();
            Guid m2 = Guid.NewGuid();

            Guid? before = m_store.SetOwner(estate.EstateID, newOwner);
            IReadOnlyList<Guid> managersBefore = m_store.SetManagers(estate.EstateID, new[] { m1, m2, m1 });
            IReadOnlyList<Guid> managersThen = m_store.SetManagers(estate.EstateID, new[] { m2 });

            Assert.That(before, Is.EqualTo(estate.EstateOwner.Guid));
            Assert.That(managersBefore, Is.Empty);
            Assert.That(managersThen, Is.EquivalentTo(new[] { m1, m2 }), "a repeated id is one manager");
            EstateSettings back = m_store.LoadEstateSettings(regionId);
            Assert.That(back.EstateOwner.Guid, Is.EqualTo(newOwner));
            Assert.That(back.EstateManagers.Select(m => m.Guid), Is.EqualTo(new[] { m2 }));
            Assert.That(back.PricePerMeter, Is.EqualTo(42), "the estate's other settings are as they were");
            Assert.That(back.EstateAccess, Does.Contain(allowed), "and so are its other lists");

            Assert.That(m_store.SetOwner(uint.MaxValue, newOwner), Is.Null);
            Assert.That(m_store.SetManagers(uint.MaxValue, new[] { m1 }), Is.Null);
        }

        // Each region of an estate keeps its own copy of the estate, read at its start (and again when another region says the estate changed). A save
        // wrote the whole copy over the row and each list it saved, so an older copy undid what was stored since: by another region, or by the admin API.

        [Test]
        public void ASaveFromAnOlderCopyWritesOnlyTheSettingsItChangedAndKeepsAnOwnerTheAdminSetMeanwhile()
        {
            UUID regionA = UUID.Random();
            EstateSettings a = m_store.LoadEstateSettings(regionA, "Shared estate", UUID.Random(), true);
            UUID regionB = UUID.Random();
            Assert.That(m_store.AssignRegion(regionB.Guid, a.EstateID).EstateFound, Is.True);
            EstateSettings b = m_store.LoadEstateSettings(regionB);   // the second region's copy, read now

            Guid newOwner = Guid.NewGuid();
            m_store.SetOwner(a.EstateID, newOwner);                    // the admin API, after both copies were read
            a.PricePerMeter = 7;
            m_store.StoreEstateSettings(a, (uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly);
            b.AllowVoice = !b.AllowVoice;
            bool voice = b.AllowVoice;
            m_store.StoreEstateSettings(b, (uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly);

            EstateSettings back = m_store.LoadEstateSettings(regionA);
            Assert.That(back.EstateOwner.Guid, Is.EqualTo(newOwner), "neither region's copy wrote its old owner back");
            Assert.That(back.PricePerMeter, Is.EqualTo(7), "the second region's save kept the first's change");
            Assert.That(back.AllowVoice, Is.EqualTo(voice));
        }

        [Test]
        public void AListSaveFromAnOlderCopyAddsAndRemovesOnlyItsOwnEntries()
        {
            UUID regionA = UUID.Random();
            EstateSettings a = m_store.LoadEstateSettings(regionA, "Shared list estate", UUID.Random(), true);
            UUID kept = UUID.Random(), dropped = UUID.Random();
            a.AddAccess(kept);
            a.AddAccess(dropped);
            a.AddBan(new EstateBan { BannedUserID = kept });
            m_store.StoreEstateSettings(a, (uint)(EstateSettings.EstateSaveOptions.EstateSaveUsers | EstateSettings.EstateSaveOptions.EstateSaveBans));
            UUID regionB = UUID.Random();
            m_store.AssignRegion(regionB.Guid, a.EstateID);
            EstateSettings b = m_store.LoadEstateSettings(regionB);

            UUID byA = UUID.Random(), byB = UUID.Random(), bannedByA = UUID.Random();
            a.AddAccess(byA);
            a.RemoveAccess(dropped);
            a.AddBan(new EstateBan { BannedUserID = bannedByA });
            m_store.StoreEstateSettings(a, (uint)(EstateSettings.EstateSaveOptions.EstateSaveUsers | EstateSettings.EstateSaveOptions.EstateSaveBans));
            b.AddAccess(byB);                                          // b's copy still has "dropped" and not "byA"
            b.RemoveBan(kept);
            m_store.StoreEstateSettings(b, (uint)(EstateSettings.EstateSaveOptions.EstateSaveUsers | EstateSettings.EstateSaveOptions.EstateSaveBans));

            EstateSettings back = m_store.LoadEstateSettings(regionA);
            Assert.That(back.EstateAccess, Is.EquivalentTo(new[] { kept, byA, byB }), "each region's addition is there and the first region's removal stays removed");
            Assert.That(back.EstateBans.Select(x => x.BannedUserID), Is.EquivalentTo(new[] { bannedByA }), "the second region's unban and the first region's ban are both kept");

            a.AddAccess(byB);                                          // an entry another writer already added is not added twice
            m_store.StoreEstateSettings(a, (uint)EstateSettings.EstateSaveOptions.EstateSaveUsers);
            Assert.That(m_store.LoadEstateSettings(regionA).EstateAccess.Count(u => u == byB), Is.EqualTo(1));
        }

        [Test]
        public void AManagerListSaveFromAnOlderCopyKeepsManagersTheAdminSetMeanwhile()
        {
            UUID region = UUID.Random();
            EstateSettings estate = m_store.LoadEstateSettings(region, "Managed estate", UUID.Random(), true);
            Guid byAdmin = Guid.NewGuid();
            m_store.SetManagers(estate.EstateID, new[] { byAdmin });

            UUID inWorld = UUID.Random();
            estate.AddEstateManager(inWorld);
            m_store.StoreEstateSettings(estate, (uint)EstateSettings.EstateSaveOptions.EstateSaveManagers);

            Assert.That(m_store.LoadEstateSettings(region).EstateManagers.Select(m => m.Guid), Is.EquivalentTo(new[] { byAdmin, inWorld.Guid }));
        }
    }
}
