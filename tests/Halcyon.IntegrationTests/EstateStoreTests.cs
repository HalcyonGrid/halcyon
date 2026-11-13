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

using System.Linq;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Data.MySQL;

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
    }
}
