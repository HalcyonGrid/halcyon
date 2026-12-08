using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 point 6 and stage 4, the border: a root region tells its neighbours the zone its avatar is in, in the one optional <c>parcel_privacy</c> map of <c>AgentPosition</c>, at once when it changes; the
    /// child agent in the neighbour holds that zone, and what the neighbour shows that viewer follows it at the moment it changes. A neighbour of 10.0.x sends no field, and reads as open.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyBorderTests
    {
        private PrivacyWorld m_world;
        private readonly List<(AgentPosition Update, UUID Agent)> m_sent = new List<(AgentPosition, UUID)>();

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
            m_sent.Clear();
            m_world.Scene.m_seeIntoRegionFromNeighbor = true;   // the region lets a neighbour's viewer see its avatars
            m_world.Scene.OutgoingChildAgentUpdateForTest = (update, presence) => m_sent.Add((update, presence.UUID));
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private static AgentPosition UpdateFor(UUID agent, ParcelPrivacyReport report)
        {
            return new AgentPosition
            {
                AgentID = agent,
                RegionHandle = Util.RegionHandleFromLocation(999, 1000),   // the region west of this one is the root
                Position = new Vector3(250f, 128f, 30f),
                Center = new Vector3(250f, 128f, 30f),
                Size = new Vector3(0f, 0f, 1.9f),
                Far = 64f,
                ParcelPrivacy = report,
            };
        }

        private static ParcelPrivacyReport Closed()
        {
            return new ParcelPrivacyReport { Zone = UUID.Random(), Parcel = UUID.Random(), AnyAVSounds = false, GroupAVSounds = true, Group = UUID.Random() };
        }

        // ---- the child agent's zone, as its root region reports it

        [Test]
        public void AClosedZoneReportedByTheRootRegionHidesThisRegionsAvatarsFromThatViewerAtOnce()
        {
            PrivacyWorld.Avatar here = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Hana Here");
            PrivacyWorld.Avatar child = m_world.AddChildAgent("Cleo Child");
            child.Presence.SceneView.SendPresenceToUs(here.Presence);
            Assert.That(child.Viewer.AvatarDataSentOf(here.Id), Is.EqualTo(1), "an open child agent is shown the region's avatars");

            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(child.Id, Closed()));

            Assert.That(child.Presence.Privacy.Zone, Is.Not.EqualTo(UUID.Zero), "the zone the root region reported");
            Assert.That(child.Viewer.KillMessages.Any(k => k.LocalIds.Contains(here.LocalId)), Is.True, "the avatars it was shown are killed the moment the report arrives");
            Assert.That(child.Viewer.WireOf(here.LocalId).Last().Kind, Is.EqualTo("Kill"));
            here.Presence.SendTerseUpdateToAllClients();
            Assert.That(child.Viewer.AvatarTersesSent.Where(t => t.Avatar == here.Id), Is.Empty, "and sent no more");
        }

        [Test]
        public void AReportThatTheViewerIsOpenAgainShowsTheAvatarsAgainAndAReportWithoutTheFieldIsOpen()
        {
            PrivacyWorld.Avatar here = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Hana Here");
            PrivacyWorld.Avatar child = m_world.AddChildAgent("Cleo Child");
            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(child.Id, Closed()));
            Assert.That(child.Viewer.AvatarDataSentOf(here.Id), Is.EqualTo(0), "closed: nothing is shown");
            child.Presence.SceneView.SendPresenceToUs(here.Presence);
            Assert.That(child.Viewer.AvatarDataSentOf(here.Id), Is.EqualTo(0), "not even by the draw distance's introduction");

            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(child.Id, null));   // an update of a root region of 10.0.x, or one that is open: no field

            Assert.That(child.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero), "no field is the open zone");
            Assert.That(child.Viewer.AvatarDataSentOf(here.Id), Is.EqualTo(1), "shown at the moment the report arrives");
        }

        [Test]
        public void ANeighbourOfThePreviousMinorSendsNoFieldAndTheViewerIsOpenWithEveryAvatarSoundAllowed()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("Cleo Child");

            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(child.Id, null));

            PrivacyRecord record = child.Presence.Privacy;
            Assert.That(record.Zone, Is.EqualTo(UUID.Zero));
            Assert.That(record.AnyAVSounds, Is.True);
            Assert.That(record.GroupAVSounds, Is.True);
            Assert.That(record.Parcel, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheReportCarriesTheSoundOptionsOfTheParcelTheRootAvatarIsOn()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent("Cleo Child");
            ParcelPrivacyReport report = Closed();

            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(child.Id, report));

            PrivacyRecord record = child.Presence.Privacy;
            Assert.That(record.Zone, Is.EqualTo(report.Zone));
            Assert.That(record.Parcel, Is.EqualTo(report.Parcel));
            Assert.That(record.AnyAVSounds, Is.False);
            Assert.That(record.GroupAVSounds, Is.True);
            Assert.That(record.Group, Is.EqualTo(report.Group));
        }

        [Test]
        public void AReportForARootAvatarOfThisRegionChangesNothing()
        {
            PrivacyWorld.Avatar root = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Rob Root");

            m_world.Scene.IncomingChildAgentDataUpdate(UpdateFor(root.Id, Closed()));

            Assert.That(root.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero), "a root's zone is its own position's, never what a message says");
        }

        // ---- the root region tells its neighbours, at once when anything changes

        [Test]
        public void ARootThatWalksOntoAClosedParcelSendsItsNeighboursTheZoneAtOnce()
        {
            Halcyon.Region.Framework.Interfaces.ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar walker = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Wanda Walker");
            m_sent.Clear();

            m_world.MoveTo(walker, new Vector3(60f, 128f, 30f));

            (AgentPosition update, UUID agent) = m_sent.Single();
            Assert.That(agent, Is.EqualTo(walker.Id));
            Assert.That(update.ParcelPrivacy, Is.Not.Null);
            Assert.That(update.ParcelPrivacy.Zone, Is.EqualTo(closed.landData.GlobalID));
            Assert.That(update.ParcelPrivacy.Parcel, Is.EqualTo(closed.landData.GlobalID));

            m_sent.Clear();
            m_world.MoveTo(walker, new Vector3(100f, 128f, 30f));
            Assert.That(m_sent.Single().Update.ParcelPrivacy, Is.Null, "leaving it: the open record is no field at all, which is how a neighbour of 10.0.x reads it too");
        }

        [Test]
        public void AToggleOfTheParcelsOptionsSendsItsNeighboursAnUpdateAtOnceAndAMoveWithinTheParcelSendsNone()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: true);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(new Vector3(60f, 128f, 30f), "Ina Inside");
            m_sent.Clear();

            m_world.SetSeeAvs(60f, 128f, false);
            Assert.That(m_sent.Count(s => s.Agent == inside.Id), Is.EqualTo(1), "the land holder closed the parcel under it");
            Assert.That(m_sent.Last().Update.ParcelPrivacy.Zone, Is.Not.EqualTo(UUID.Zero));

            m_sent.Clear();
            m_world.MoveTo(inside, new Vector3(40f, 100f, 30f));   // another cell of the same parcel: the same record in content
            Assert.That(m_sent, Is.Empty, "nothing changed that a neighbour needs");

            Halcyon.Region.Framework.Interfaces.ILandObject parcel = m_world.Land.GetLandObject(40f, 100f);
            LandData changed = parcel.landData.Copy();
            changed.AnyAVSounds = false;
            m_world.Land.UpdateLandObject(parcel.landData.LocalID, changed);   // an option of the sounds
            Assert.That(m_sent.Count(s => s.Agent == inside.Id), Is.EqualTo(1));
            Assert.That(m_sent.Last().Update.ParcelPrivacy.AnyAVSounds, Is.False);
        }

        [Test]
        public void AnUpdateOfARootRegionThatTheNeighbourReadsHidesTheNeighboursAvatarsFromThatViewer()
        {
            // two regions in one process: the root's update leaves the first and is the neighbour's incoming update, as the local comms (and the REST endpoint, which unpacks the same map) deliver it
            using PrivacyWorld neighbour = new PrivacyWorld(1001, 1000);
            PrivacyWorld.Avatar there = neighbour.AddAvatar(new Vector3(20f, 128f, 30f), "Nelly There");
            PrivacyWorld.Avatar child = neighbour.AddChildAgent("Cleo Child");
            child.Presence.SceneView.SendPresenceToUs(there.Presence);
            Assert.That(child.Viewer.AvatarDataSentOf(there.Id), Is.EqualTo(1));

            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar root = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Rob Root");
            m_sent.Clear();
            m_world.MoveTo(root, new Vector3(60f, 128f, 30f));
            AgentPosition update = m_sent.Single().Update;

            OSDMap onTheWire = (OSDMap)OSDParser.DeserializeJson(OSDParser.SerializeJsonString(update.Pack()));   // the REST client's JSON, and the endpoint's read of it
            AgentPosition received = new AgentPosition();
            received.Unpack(onTheWire);
            received.AgentID = child.Id;   // the neighbour knows the resident by the same id; the test's two worlds made different ones
            received.RegionHandle = Util.RegionHandleFromLocation(1000, 1000);
            received.Position = new Vector3(250f, 128f, 30f);
            neighbour.Scene.IncomingChildAgentDataUpdate(received);

            Assert.That(child.Presence.Privacy.Zone, Is.EqualTo(update.ParcelPrivacy.Zone));
            Assert.That(child.Viewer.KillMessages.Any(k => k.LocalIds.Contains(there.LocalId)), Is.True, "the neighbour's avatars are killed for the viewer on the closed parcel");
        }
    }
}
