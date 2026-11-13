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

using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>The grid's region table: a registered region can be found, updated and removed.</summary>
    [TestFixture]
    public class GridStoreTests
    {
        [Test]
        public void RegionProfileRoundTrips()
        {
            MySQLGridData grid = new MySQLGridData();
            grid.Initialize(HalcyonDatabase.CoreConnectionString);

            uint x = 5000 + (uint)(UUID.Random().GetHashCode() & 0xff);
            uint y = 5000;
            RegionProfileData profile = new RegionProfileData
            {
                UUID = UUID.Random(),
                regionName = "Grid test " + UUID.Random().ToString().Substring(0, 8),
                regionHandle = Utils.UIntsToLong(x * 256, y * 256),
                regionLocX = x,
                regionLocY = y,
                serverHostName = "sim.example.org",
                serverPort = 9000,
                httpPort = 9000,
                regionSendKey = "send",
                regionRecvKey = "recv",
                regionSecret = "secret",
                owner_uuid = UUID.Random(),
                maturity = 1,
            };

            Assert.That(grid.AddProfile(profile), Is.EqualTo(DataResponse.RESPONSE_OK));

            RegionProfileData byId = grid.GetProfileByUUID(profile.UUID);
            RegionProfileData byName = grid.GetProfileByString(profile.regionName);
            RegionProfileData byHandle = grid.GetProfileByHandle(profile.regionHandle);

            Assert.That(byId, Is.Not.Null);
            Assert.That(byName, Is.Not.Null);
            Assert.That(byHandle, Is.Not.Null);
            Assert.That(byId.regionName, Is.EqualTo(profile.regionName));
            Assert.That(byId.serverHostName, Is.EqualTo("sim.example.org"));
            Assert.That(byId.owner_uuid, Is.EqualTo(profile.owner_uuid));
            Assert.That(byName.UUID, Is.EqualTo(profile.UUID));
            Assert.That(byHandle.UUID, Is.EqualTo(profile.UUID));
            Assert.That(grid.AuthenticateSim(profile.UUID, profile.regionHandle, "secret"), Is.True);
            Assert.That(grid.AuthenticateSim(profile.UUID, profile.regionHandle, "wrong"), Is.False);

            profile.serverHostName = "moved.example.org";
            Assert.That(grid.UpdateProfile(profile), Is.EqualTo(DataResponse.RESPONSE_OK));
            Assert.That(grid.GetProfileByUUID(profile.UUID).serverHostName, Is.EqualTo("moved.example.org"));

            grid.DeleteProfile(profile.UUID.ToString());
            Assert.That(grid.GetProfileByUUID(profile.UUID), Is.Null);

            grid.Dispose();
        }
    }
}
