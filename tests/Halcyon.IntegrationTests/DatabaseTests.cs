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
using OpenSim.Data.MySQL;
using OpenSim.Framework;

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
    }
}
