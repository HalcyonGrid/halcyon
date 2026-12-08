using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The parcel privacy settings on the wire (handoff brief 123 item P1): all three are sent in <c>ParcelProperties</c> (a viewer enables its controls only when it has all three), read from the
    /// <c>ParcelPropertiesUpdate</c> capability's body when the viewer sent them, and applied under the same right as the other land options (<c>GroupPowers.LandOptions</c>), checked here and never taken
    /// from the viewer's greyed control. A body without them (an older viewer, or the UDP form of the message, which has none) changes nothing. The messages are LibreMetaverse's own
    /// (<c>ParcelPropertiesMessage</c>, <c>ParcelPropertiesUpdateMessage</c>), whose wire form the golden files already pin: no message of Halcyon's changes.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyPropertiesTests
    {
        private Scene m_scene;
        private LandManagementModule m_land;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9293, 1000, 1000);
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_land, m_scene);
            m_scene.LandChannel = new LandChannel(m_scene, m_land);
            m_land.ResetSimLandObjects();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ILandObject Parcel { get { return m_land.AllParcels().Single(); } }

        // ---- sent

        private ParcelPropertiesMessage Sent(LandData land)
        {
            ParcelPropertiesMessage sent = null;
            IEventQueue queue = Substitute.For<IEventQueue>();
            queue.When(q => q.ParcelProperties(Arg.Any<ParcelPropertiesMessage>(), Arg.Any<UUID>(), Arg.Any<int>(), Arg.Any<bool>())).Do(c => sent = c.Arg<ParcelPropertiesMessage>());
            m_scene.RegisterModuleInterface<IEventQueue>(queue);

            LLClientView view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            typeof(LLClientView).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, m_scene);
            typeof(LLClientView).GetField("m_agentId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, UUID.Random());

            view.SendLandProperties(1, false, 0, land, 1f, 100, 1000, 0);
            return sent;
        }

        [Test]
        public void AllThreeAreSentInParcelPropertiesSoTheViewerEnablesItsControls()
        {
            LandData land = new LandData { SeeAVs = false, AnyAVSounds = true, GroupAVSounds = false };

            ParcelPropertiesMessage sent = Sent(land);

            Assert.That(sent, Is.Not.Null, "the message was queued");
            Assert.That(sent.SeeAVs, Is.False);
            Assert.That(sent.AnyAVSounds, Is.True);
            Assert.That(sent.GroupAVSounds, Is.False);
            OSDMap parcelData = (OSDMap)((OSDArray)sent.Serialize()["ParcelData"])[0];
            Assert.That(parcelData.ContainsKey("SeeAVs") && parcelData.ContainsKey("AnyAVSounds") && parcelData.ContainsKey("GroupAVSounds"), Is.True, "the viewer reads them only when all three are there");
            Assert.That(parcelData["SeeAVs"].AsBoolean(), Is.False);
        }

        [Test]
        public void AParcelThatWasNeverClosedSendsAllThreeOn()
        {
            ParcelPropertiesMessage sent = Sent(new LandData());

            Assert.That(new[] { sent.SeeAVs, sent.AnyAVSounds, sent.GroupAVSounds }, Is.EqualTo(new[] { true, true, true }));
        }

        // ---- read from the capability's body

        private static string Body(Action<ParcelPropertiesUpdateMessage> fill, params string[] leaveOut)
        {
            ParcelPropertiesUpdateMessage message = new ParcelPropertiesUpdateMessage
            {
                LocalID = 5, Name = "Mine", Desc = "d", MediaURL = "", MusicURL = "", MediaType = "none/none", MediaDesc = "", ParcelFlags = ParcelFlags.None,
            };
            fill?.Invoke(message);
            OSDMap map = message.Serialize();
            foreach (string key in leaveOut)
                map.Remove(key);
            return OSDParser.SerializeLLSDXmlString(map);
        }

        [Test]
        public void TheBodyOfTheCapabilityGivesTheThreeAsTheViewerSentThem()
        {
            string body = Body(m => { m.SeeAVs = false; m.AnyAVSounds = true; m.GroupAVSounds = false; });

            LandUpdateArgs args = LandManagementModule.ReadPropertiesUpdate(body, out int parcelId);

            Assert.That(parcelId, Is.EqualTo(5));
            Assert.That(args.SeeAVs, Is.EqualTo(false));
            Assert.That(args.AnyAVSounds, Is.EqualTo(true));
            Assert.That(args.GroupAVSounds, Is.EqualTo(false));
            Assert.That(args.Name, Is.EqualTo("Mine"), "and the rest as before");
        }

        [Test]
        public void ABodyWithoutThemSaysNothingAboutThem()
        {
            string body = Body(null, "see_avs", "any_av_sounds", "group_av_sounds");

            LandUpdateArgs args = LandManagementModule.ReadPropertiesUpdate(body, out int _);

            Assert.That(args.SeeAVs, Is.Null);
            Assert.That(args.AnyAVSounds, Is.Null);
            Assert.That(args.GroupAVSounds, Is.Null);
        }

        // ---- applied

        private LandUpdateArgs Args(ILandObject parcel, bool? see, bool? any, bool? group)
        {
            LandData d = parcel.landData;
            return new LandUpdateArgs
            {
                AuthBuyerID = d.AuthBuyerID, Category = d.Category, Desc = d.Description, GroupID = d.GroupID, LandingType = d.LandingType, MediaID = d.MediaID,
                MediaURL = d.MediaURL ?? "", MusicURL = d.MusicURL ?? "", Name = d.Name, ParcelFlags = d.Flags, SalePrice = d.SalePrice, SnapshotID = d.SnapshotID,
                UserLocation = d.UserLocation, UserLookAt = d.UserLookAt, MediaType = d.MediaType, MediaDescription = d.MediaDescription,
                SeeAVs = see, AnyAVSounds = any, GroupAVSounds = group,
            };
        }

        private MockClientAPI Owner(ILandObject parcel)
        {
            return new MockClientAPI { AgentId = parcel.landData.OwnerID, Scene = m_scene };
        }

        [Test]
        public void AnOwnerClosesAParcelAndTheOtherTwoStayAsTheyWere()
        {
            ILandObject parcel = Parcel;

            parcel.updateLandProperties(Args(parcel, false, null, null), Owner(parcel));

            LandData now = Parcel.landData;
            Assert.That(now.SeeAVs, Is.False);
            Assert.That(now.AnyAVSounds, Is.True);
            Assert.That(now.GroupAVSounds, Is.True);
        }

        [Test]
        public void AllThreeCanBeSetAtOnceAndOpenedAgain()
        {
            ILandObject parcel = Parcel;
            parcel.updateLandProperties(Args(parcel, false, false, false), Owner(parcel));
            Assert.That(new[] { Parcel.landData.SeeAVs, Parcel.landData.AnyAVSounds, Parcel.landData.GroupAVSounds }, Is.EqualTo(new[] { false, false, false }));

            parcel.updateLandProperties(Args(Parcel, true, true, true), Owner(Parcel));

            Assert.That(new[] { Parcel.landData.SeeAVs, Parcel.landData.AnyAVSounds, Parcel.landData.GroupAVSounds }, Is.EqualTo(new[] { true, true, true }));
        }

        [Test]
        public void AnUpdateThatSaysNothingAboutThemLeavesAClosedParcelClosed()
        {
            ILandObject parcel = Parcel;
            parcel.updateLandProperties(Args(parcel, false, false, false), Owner(parcel));

            Parcel.updateLandProperties(Args(Parcel, null, null, null), Owner(Parcel));

            Assert.That(new[] { Parcel.landData.SeeAVs, Parcel.landData.AnyAVSounds, Parcel.landData.GroupAVSounds }, Is.EqualTo(new[] { false, false, false }));
        }

        [Test]
        public void SomeoneWithoutTheLandOptionsRightChangesNothing()
        {
            ILandObject parcel = Parcel;
            m_scene.Permissions.OnEditParcel += (user, p, power, scene) => power != GroupPowers.LandOptions;

            parcel.updateLandProperties(Args(parcel, false, false, false), Owner(parcel));

            Assert.That(new[] { Parcel.landData.SeeAVs, Parcel.landData.AnyAVSounds, Parcel.landData.GroupAVSounds }, Is.EqualTo(new[] { true, true, true }));
        }

        [Test]
        public void TheLandOptionsRightAloneIsEnoughToChangeThem()
        {
            ILandObject parcel = Parcel;
            m_scene.Permissions.OnEditParcel += (user, p, power, scene) => power == GroupPowers.LandOptions;

            parcel.updateLandProperties(Args(parcel, false, true, false), Owner(parcel));

            Assert.That(new[] { Parcel.landData.SeeAVs, Parcel.landData.AnyAVSounds, Parcel.landData.GroupAVSounds }, Is.EqualTo(new[] { false, true, false }));
        }

        private IClientAPI OwnerClient()
        {
            IClientAPI client = Substitute.For<IClientAPI>();
            client.AgentId.Returns(m_land.AllParcels().First().landData.OwnerID);
            m_scene.Permissions.OnEditParcel += (user, p, power, scene) => true;
            return client;
        }

        [Test]
        public void AParcelMadeByDividingAClosedOneIsClosedToo()
        {
            ILandObject parcel = Parcel;
            parcel.updateLandProperties(Args(parcel, false, null, null), Owner(parcel));
            UUID original = parcel.landData.GlobalID;

            m_land.handleParcelDivideRequest(0, 0, 128, 256, OwnerClient());   // the viewer's divide, through the region's own subdivide

            ILandObject west = m_land.GetLandObject(10, 10), east = m_land.GetLandObject(200, 10);
            Assert.That(west.landData.GlobalID, Is.Not.EqualTo(east.landData.GlobalID), "the land is two parcels now");
            Assert.That(new[] { west.landData.SeeAVs, east.landData.SeeAVs }, Is.EqualTo(new[] { false, false }), "the new parcel is closed as the one it was cut from");
            Assert.That(new[] { west.landData.AnyAVSounds, east.landData.AnyAVSounds, west.landData.GroupAVSounds, east.landData.GroupAVSounds }, Is.EqualTo(new[] { true, true, true, true }));
            Assert.That(new[] { west.landData.GlobalID, east.landData.GlobalID }, Does.Contain(original), "one of them is the parcel it was cut from");
        }

        [Test]
        public void WhenParcelsAreJoinedTheMasterParcelsOwnOptionsWin()
        {
            m_land.handleParcelDivideRequest(0, 0, 128, 256, OwnerClient());
            ILandObject west = m_land.GetLandObject(10, 10), east = m_land.GetLandObject(200, 10);
            LandData closedWest = west.landData.Copy();
            closedWest.SeeAVs = false;
            m_land.UpdateLandObject(west.landData.LocalID, closedWest);   // the west one is closed, the east one open

            m_land.handleParcelJoinRequest(0, 0, 256, 256, OwnerClient());   // the west one is first in the selection: the master

            ILandObject joined = Parcel;
            Assert.That(joined.landData.SeeAVs, Is.False, "the master's option wins: the parcel the slave's land joins keeps its own");
        }

        [Test]
        public void WhenTheSlaveIsClosedAndTheMasterOpenTheJoinedParcelIsOpen()
        {
            m_land.handleParcelDivideRequest(0, 0, 128, 256, OwnerClient());
            ILandObject west = m_land.GetLandObject(10, 10), east = m_land.GetLandObject(200, 10);
            LandData closedEast = east.landData.Copy();
            closedEast.SeeAVs = false;
            m_land.UpdateLandObject(east.landData.LocalID, closedEast);

            m_land.handleParcelJoinRequest(0, 0, 256, 256, OwnerClient());

            Assert.That(Parcel.landData.SeeAVs, Is.True, "the slave's option goes with the slave");
        }
    }
}
