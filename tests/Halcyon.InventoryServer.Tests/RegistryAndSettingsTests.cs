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
    public class CapabilityRegistryTests
    {
        private DateTime m_now;
        private CapabilityRegistry m_registry;

        [SetUp]
        public void Clock()
        {
            m_now = new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
            m_registry = new CapabilityRegistry(TimeSpan.FromSeconds(180), () => m_now);
        }

        [Test]
        public void ARegisteredCapabilityMapsToItsAgentAndSession()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            m_registry.Add(cap, agent, session);

            CapabilityGrant grant;
            Assert.That(m_registry.TryGet(cap, out grant), Is.True);
            Assert.That(grant.AgentId, Is.EqualTo(agent));
            Assert.That(grant.SecureSessionId, Is.EqualTo(session));
            Assert.That(m_registry.TryGet(UUID.Random(), out grant), Is.False, "an unknown capability");
        }

        [Test]
        public void ACapabilityEndsWithItsLeaseAndARenewalExtendsIt()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            CapabilityGrant grant;
            m_registry.Add(cap, agent, session);

            m_now += TimeSpan.FromSeconds(179);
            Assert.That(m_registry.TryGet(cap, out grant), Is.True);
            FetchFailures failures = grant.Failures;

            m_registry.Add(cap, agent, session);    // the region's renewal
            m_now += TimeSpan.FromSeconds(179);
            Assert.That(m_registry.TryGet(cap, out grant), Is.True, "renewed 179 s ago");
            Assert.That(grant.Failures, Is.SameAs(failures), "a renewal keeps the capability's state");

            m_now += TimeSpan.FromSeconds(1);
            Assert.That(m_registry.TryGet(cap, out grant), Is.False, "180 s after the last ADDCAP");
            Assert.That(m_registry.Count, Is.EqualTo(0), "an expired grant is forgotten when it is asked for");
        }

        [Test]
        public void ARegistrationForAnotherAgentReplacesTheOldOne()
        {
            UUID cap = UUID.Random(), other = UUID.Random();
            m_registry.Add(cap, UUID.Random(), UUID.Random());
            CapabilityGrant before;
            m_registry.TryGet(cap, out before);

            m_registry.Add(cap, other, UUID.Random());

            CapabilityGrant after;
            m_registry.TryGet(cap, out after);
            Assert.That(after.AgentId, Is.EqualTo(other));
            Assert.That(after.Failures, Is.Not.SameAs(before.Failures));
        }

        [Test]
        public void RemovingWorksAtOnceAndRemovingAnUnknownCapabilityDoesNothing()
        {
            UUID cap = UUID.Random();
            m_registry.Add(cap, UUID.Random(), UUID.Random());

            m_registry.Remove(cap);
            m_registry.Remove(UUID.Random());

            CapabilityGrant grant;
            Assert.That(m_registry.TryGet(cap, out grant), Is.False);
        }

        [Test]
        public void SweepForgetsOnlyExpiredRegistrations()
        {
            m_registry.Add(UUID.Random(), UUID.Random(), UUID.Random());
            m_now += TimeSpan.FromSeconds(100);
            UUID young = UUID.Random();
            m_registry.Add(young, UUID.Random(), UUID.Random());
            m_now += TimeSpan.FromSeconds(100);

            Assert.That(m_registry.Sweep(), Is.EqualTo(1));
            CapabilityGrant grant;
            Assert.That(m_registry.TryGet(young, out grant), Is.True);
        }
    }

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
