/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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

using System;
using System.Linq;
using Halcyon.Configuration;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.InventoryServer.Tests
{
    [TestFixture]
    public class InventoryServerSettingsTests
    {
        [Test]
        public void TheDefaultsAreTheAdrsPortsAndLease()
        {
            InventoryServerSettings settings = InventoryServerSettings.FromConfig(new ConfigSource());

            Assert.That(settings.ViewerPort, Is.EqualTo(8004));
            Assert.That(settings.InternalPort, Is.EqualTo(8005));
            Assert.That(settings.Lease, Is.EqualTo(TimeSpan.FromSeconds(180)));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.Zero), "one copy, or a proxy that retries: stop at once");
            Assert.That(settings.LibrariesXmlFile, Is.EqualTo("./inventory/Libraries.xml"));
            Assert.That(settings.Problems().Count(), Is.EqualTo(2), "no token and no connection string");
        }

        [Test]
        public void TheFileIsRead()
        {
            TomlConfigSource toml = TomlConfigSource.Parse(
                "[InventoryServer]\n" +
                "listen_address = \"127.0.0.1\"\n" +
                "viewer_port = 9104\n" +
                "internal_port = 9105\n" +
                "token = \"secret\"\n" +
                "lease_seconds = 90\n" +
                "shutdown_drain_seconds = 7\n" +
                "inventory_connection_string = \"Server=db\"\n" +
                "[Library]\n" +
                "LibrariesXMLFile = \"/srv/inventory/Libraries.xml\"\n" +
                "LibraryName = \"Library\"\n", "test");

            InventoryServerSettings settings = InventoryServerSettings.FromConfig(toml);

            Assert.That(settings.ListenAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(settings.ViewerPort, Is.EqualTo(9104));
            Assert.That(settings.InternalPort, Is.EqualTo(9105));
            Assert.That(settings.Token, Is.EqualTo("secret"));
            Assert.That(settings.Lease, Is.EqualTo(TimeSpan.FromSeconds(90)));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.FromSeconds(7)));
            Assert.That(settings.InventoryConnectionString, Is.EqualTo("Server=db"));
            Assert.That(settings.LibrariesXmlFile, Is.EqualTo("/srv/inventory/Libraries.xml"));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void TheRegistrationCacheDefaultsToFiveSecondsAndZeroTurnsItOff()
        {
            Assert.That(InventoryServerSettings.FromConfig(new ConfigSource()).RegistrationCache, Is.EqualTo(TimeSpan.FromSeconds(5)));

            InventoryServerSettings off = InventoryServerSettings.FromConfig(TomlConfigSource.Parse(
                "[InventoryServer]\ntoken = \"t\"\ninventory_connection_string = \"c\"\nregistration_cache_seconds = 0\n", "test"));
            Assert.That(off.RegistrationCache, Is.EqualTo(TimeSpan.Zero));
            Assert.That(off.Problems(), Is.Empty);

            InventoryServerSettings thirty = InventoryServerSettings.FromConfig(TomlConfigSource.Parse(
                "[InventoryServer]\ntoken = \"t\"\ninventory_connection_string = \"c\"\nregistration_cache_seconds = 30\n", "test"));
            Assert.That(thirty.RegistrationCache, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(thirty.Problems(), Is.Empty);
        }

        [TestCase(31)]
        [TestCase(3600)]
        [TestCase(-1)]
        public void ACacheLifeAboveThirtySecondsOrBelowZeroIsAProblem(int seconds)
        {
            InventoryServerSettings settings = new InventoryServerSettings
            {
                Token = "t", InventoryConnectionString = "c", RegistrationCache = TimeSpan.FromSeconds(seconds),
            };

            Assert.That(settings.Problems().Single(), Does.Contain("registration_cache_seconds"));
        }

        [Test]
        public void ALeaseTheStoreCannotHoldIsAStartUpProblemNotARuntimeError()
        {
            // The lease is the key's lifetime in the shared store, whose maximum is 400 days; a longer one would fail every ADDCAP.
            InventoryServerSettings fine = new InventoryServerSettings { Token = "t", InventoryConnectionString = "c", Lease = TimeSpan.FromDays(400) };
            Assert.That(fine.Problems(), Is.Empty);

            foreach (int seconds in new[] { 400 * 86400 + 1, Int32.MaxValue })
            {
                InventoryServerSettings settings = InventoryServerSettings.FromConfig(TomlConfigSource.Parse(
                    "[InventoryServer]\ntoken = \"t\"\ninventory_connection_string = \"c\"\nlease_seconds = " + seconds + "\n", "test"));
                Assert.That(settings.Problems().Single(), Does.Contain("lease_seconds").And.Contain("400 days"));
            }

            Assert.Throws<ArgumentOutOfRangeException>(() => new CapabilityRegistry(new MemoryRegistrationStore(), TimeSpan.FromDays(401), TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void ANegativeDrainIsAProblem()
        {
            InventoryServerSettings settings = new InventoryServerSettings { Token = "t", InventoryConnectionString = "c", ShutdownDrain = TimeSpan.FromSeconds(-1) };

            Assert.That(settings.Problems().Single(), Does.Contain("shutdown_drain_seconds"));
        }

        [Test]
        public void TheControlRoutesMayNotShareTheViewersPort()
        {
            InventoryServerSettings settings = new InventoryServerSettings { Token = "t", InventoryConnectionString = "c", ViewerPort = 8004, InternalPort = 8004 };

            Assert.That(settings.Problems().Single(), Does.Contain("viewer_port and internal_port"));
        }
    }
}
