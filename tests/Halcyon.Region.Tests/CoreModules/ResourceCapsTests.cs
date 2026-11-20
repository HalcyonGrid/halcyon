using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>AttachmentResources</c> and <c>LandResources</c> as the viewer's panels use them (handoff brief 20 session C item 6, <c>docs/estate-capabilities.md</c>; Firestorm <c>llfloatermyscripts.cpp</c>,
    /// <c>llpanelwearing.cpp</c> and <c>llfloaterscriptlimits.cpp</c>): the agent's attachments by point, and the scripted objects over a parcel for those who may list them. Halcyon sends what it
    /// knows and no number it does not have (memory, URLs, summary).
    /// </summary>
    [TestFixture]
    public class ResourceCapsTests
    {
        private Scene m_scene;
        private LandManagementModule m_land;
        private readonly UUID m_owner = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private readonly AgentRateLimiter m_reads = new AgentRateLimiter();
        private const string Url = "https://sim.example:9000/CAPS/abc";

        [SetUp]
        public void SetUp()
        {
            m_rezzed.Clear();
            m_scene = SceneHelper.CreateFullScene(9281, 1000, 1000);
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(m_land, m_scene);
            m_land.ResetSimLandObjects();
            m_scene.LandChannel = new LandChannel(m_scene, m_land);

            // The permissions module is not in the test scene: the parcel's owner may list it, nobody else.
            UUID owner = m_owner;
            m_scene.Permissions.OnEditParcel += (user, parcel, powers, scene) => user == owner;
        }

        [TearDown]
        public void TearDown() { SceneHelper.TearDownScene(m_scene); }

        private ResourceCapsModule.ResourceCaps Caps(UUID agent, AgentRateLimiter limiter = null)
        {
            return new ResourceCapsModule.ResourceCaps(m_scene, agent, limiter ?? m_reads, Url);
        }

        private SceneObjectGroup Rez(string name, bool scripted, Vector3? at = null, UUID? owner = null)
        {
            SceneObjectPart root = new SceneObjectPart(owner ?? m_owner, PrimitiveBaseShape.CreateBox(), at ?? new Vector3(100, 100, 30), Quaternion.Identity, Vector3.Zero, false);
            root.Name = name;
            root.OwnerID = owner ?? m_owner;
            root.UUID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (scripted)
                root.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "script", InvType = (int)InventoryType.LSL, Type = (int)AssetType.LSLText, OwnerID = root.OwnerID }, false, false);
            m_scene.AddNewSceneObject(group, false);
            m_rezzed.Add(group);
            return group;
        }

        private readonly List<SceneObjectGroup> m_rezzed = new List<SceneObjectGroup>();

        // The region's land counting (UpdateLandPrimCounts) walks the scene's objects; here the parcel is told directly.
        private void CountOverParcel()
        {
            Parcel().resetLandPrimCounts();   // the region may have counted them already (a timer does it): start from nothing so each is there once
            foreach (SceneObjectGroup group in m_rezzed)
                Parcel().addPrimToCount(group);
        }

        private ScenePresence Present(UUID id)
        {
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = 777, IsChildAgent = false };
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private ILandObject Parcel() { return m_land.AllParcels().Single(); }

        // ---- AttachmentResources

        [Test]
        public void AnAgentWithNoAttachmentsGetsAnEmptyList()
        {
            Present(m_owner);

            ResourceCapsModule.ResourceCaps.Reply reply = Caps(m_owner).Attachments();

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(((OSDArray)((OSDMap)reply.Body)["attachments"]), Is.Empty);
        }

        [Test]
        public void TheAgentsAttachmentsAreListedByPointWithTheNameTheViewerShows()
        {
            ScenePresence presence = Present(m_owner);
            SceneObjectGroup hat = Rez("Hat", false), pet = Rez("Pet", false), hud = Rez("Meter", false);
            hat.SetAttachmentPoint(2);   // Skull
            pet.SetAttachmentPoint(2);
            hud.SetAttachmentPoint(35);  // a HUD point
            presence.AddAttachment(hat);
            presence.AddAttachment(pet);
            presence.AddAttachment(hud);

            OSDArray points = (OSDArray)((OSDMap)Caps(m_owner).Attachments().Body)["attachments"];

            Assert.That(points, Has.Count.EqualTo(2));
            OSDMap skull = points.Cast<OSDMap>().Single(p => p.ContainsKey("location"));
            Assert.That(skull["location"].AsString(), Is.EqualTo("Skull"), "the viewer's own string for the point");
            Assert.That(((OSDArray)skull["objects"]).Cast<OSDMap>().Select(o => o["name"].AsString()), Is.EquivalentTo(new[] { "Hat", "Pet" }));
            Assert.That(((OSDArray)skull["objects"]).Cast<OSDMap>().Select(o => o["id"].AsUUID()), Is.EquivalentTo(new[] { hat.UUID, pet.UUID }));
            OSDMap hudEntry = points.Cast<OSDMap>().Single(p => !p.ContainsKey("location"));
            Assert.That(((OSDMap)((OSDArray)hudEntry["objects"])[0])["name"].AsString(), Is.EqualTo("Meter"), "a point the viewer has no name for is listed without a location");
        }

        [Test]
        public void NoNumberIsMadeUpForWhatHalcyonDoesNotKnow()
        {
            ScenePresence presence = Present(m_owner);
            SceneObjectGroup hat = Rez("Hat", true);
            hat.SetAttachmentPoint(2);
            presence.AddAttachment(hat);

            OSDMap body = (OSDMap)Caps(m_owner).Attachments().Body;

            Assert.That(body.ContainsKey("summary"), Is.False, "no summary: the viewer shows nothing for memory and URLs");
            OSDMap item = (OSDMap)((OSDArray)((OSDMap)((OSDArray)body["attachments"])[0])["objects"])[0];
            Assert.That(((OSDMap)item["resources"]).ContainsKey("memory"), Is.False);
            Assert.That(((OSDMap)item["resources"]).ContainsKey("urls"), Is.False);
        }

        [Test]
        public void AnAttachmentNameWithCharactersXmlCannotCarryIsCleanedAndTheAnswerSerialises()
        {
            ScenePresence presence = Present(m_owner);
            SceneObjectGroup hat = Rez("Hat￿\u0001\uD800 X", false);
            hat.SetAttachmentPoint(2);
            presence.AddAttachment(hat);

            OSD body = Caps(m_owner).Attachments().Body;

            Assert.That(() => OSDParser.SerializeLLSDXmlString(body), Throws.Nothing);
            Assert.That(OSDParser.DeserializeLLSDXml(OSDParser.SerializeLLSDXmlString(body)).ToString(), Does.Contain("Hat"));
        }

        [Test]
        public void AnAgentWhoIsNotInTheRegionAsARootAgentGetsNothingAndAnotherAgentsAttachmentsAreNotThere()
        {
            ScenePresence presence = Present(m_owner);
            SceneObjectGroup hat = Rez("Hat", false);
            hat.SetAttachmentPoint(2);
            presence.AddAttachment(hat);

            Assert.That(((OSDArray)((OSDMap)Caps(m_stranger).Attachments().Body)["attachments"]), Is.Empty, "it is the capability's agent's list, whoever is in the region");
        }

        [Test]
        public void TheAttachmentListIsRateLimitedPerAgent()
        {
            AgentRateLimiter limiter = new AgentRateLimiter();
            for (int i = 0; i < ResourceCapsModule.ResourceCaps.ReadsPerMinute; i++)
                Assert.That(Caps(m_owner, limiter).Attachments().Status, Is.EqualTo(200));

            Assert.That(Caps(m_owner, limiter).Attachments().Status, Is.EqualTo(429));
        }

        // ---- LandResources

        private static OSDMap Post(UUID parcel) { return new OSDMap { ["parcel_id"] = OSD.FromUUID(parcel) }; }

        [Test]
        public void TheParcelPostIsAnsweredWithTheTwoUrlsTheViewerReads()
        {
            UUID parcel = Parcel().landData.GlobalID;

            ResourceCapsModule.ResourceCaps.Reply reply = Caps(m_owner).Land(Post(parcel));

            Assert.That(reply.Status, Is.EqualTo(200));
            OSDMap body = (OSDMap)reply.Body;
            Assert.That(body["ScriptResourceSummary"].AsString(), Is.EqualTo(Url + "/summary/" + parcel));
            Assert.That(body["ScriptResourceDetails"].AsString(), Is.EqualTo(Url + "/details/" + parcel));
        }

        [Test]
        public void TheDetailsListTheScriptedObjectsOverTheParcelWithTheFieldsTheViewerReads()
        {
            SceneObjectGroup scripted = Rez("Door", true, new Vector3(50, 60, 25));
            Rez("Plain box", false);
            CountOverParcel();
            UUID parcel = Parcel().landData.GlobalID;

            ResourceCapsModule.ResourceCaps.Reply reply = Caps(m_owner).LandGet("/CAPS/abc/details/" + parcel);

            Assert.That(reply.Status, Is.EqualTo(200));
            OSDMap entry = (OSDMap)((OSDArray)((OSDMap)reply.Body)["parcels"]).Single();
            Assert.That(entry["id"].AsUUID(), Is.EqualTo(parcel));
            Assert.That(entry["local_id"].AsInteger(), Is.EqualTo(Parcel().landData.LocalID));
            Assert.That(entry.ContainsKey("name"), Is.True);
            OSDMap item = (OSDMap)((OSDArray)entry["objects"]).Single();
            Assert.That(item["id"].AsUUID(), Is.EqualTo(scripted.UUID));
            Assert.That(item["name"].AsString(), Is.EqualTo("Door"));
            Assert.That(item["owner_id"].AsUUID(), Is.EqualTo(m_owner));
            Assert.That(item["is_group_owned"].AsBoolean(), Is.False);
            OSDArray location = (OSDArray)item["location"];
            Assert.That((location[0].AsReal(), location[1].AsReal(), location[2].AsReal()), Is.EqualTo((50.0, 60.0, 25.0)));
            Assert.That(((OSDMap)item["resources"]).ContainsKey("memory"), Is.False, "no memory number is made up");
            Assert.That(((OSDMap)item["resources"]).ContainsKey("urls"), Is.False);
        }

        [Test]
        public void TheSummaryIsAnEmptyMapBecauseHalcyonHasNeitherBudgetNorCount()
        {
            UUID parcel = Parcel().landData.GlobalID;

            ResourceCapsModule.ResourceCaps.Reply reply = Caps(m_owner).LandGet("/CAPS/abc/summary/" + parcel);

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(((OSDMap)reply.Body).ContainsKey("summary"), Is.False);
        }

        [Test]
        public void AgentsWhoMayNotListTheParcelAreRefusedAtEveryStep()
        {
            Rez("Door", true);
            CountOverParcel();
            UUID parcel = Parcel().landData.GlobalID;

            Assert.That(Caps(m_stranger).Land(Post(parcel)).Status, Is.EqualTo(403), "the test ParcelObjectOwnersRequest uses");
            Assert.That(Caps(m_stranger).LandGet("/x/details/" + parcel).Status, Is.EqualTo(403), "a URL passed on is checked again");
            Assert.That(Caps(m_stranger).LandGet("/x/summary/" + parcel).Status, Is.EqualTo(403));
        }

        [Test]
        public void ThePlaceTheViewerWasTold_ByTheFakeIdOfALocation_IsFoundToo()
        {
            UUID fake = Util.BuildFakeParcelID(m_scene.RegionInfo.RegionHandle, 100, 100);

            Assert.That(Caps(m_owner).Land(Post(fake)).Status, Is.EqualTo(200));
        }

        [Test]
        public void AParcelThatIsNotInThisRegionABadBodyAndANullIdAreRefused()
        {
            Assert.That(Caps(m_owner).Land(Post(UUID.Random())).Status, Is.EqualTo(404));
            Assert.That(Caps(m_owner).Land(Post(UUID.Zero)).Status, Is.EqualTo(404));
            Assert.That(Caps(m_owner).Land(new OSDArray()).Status, Is.EqualTo(400));
            Assert.That(Caps(m_owner).Land(null).Status, Is.EqualTo(400));
            Assert.That(Caps(m_owner).Land(new OSDMap { ["parcel_id"] = OSD.FromString("not an id") }).Status, Is.EqualTo(400));
            Assert.That(Caps(m_owner).LandGet("/x/details/not-an-id").Status, Is.EqualTo(404));
            Assert.That(Caps(m_owner).LandGet("/x/other/" + Parcel().landData.GlobalID).Status, Is.EqualTo(404));
            Assert.That(Caps(m_owner).LandGet("").Status, Is.EqualTo(404));
        }

        [Test]
        public void TheDetailsAreBoundedAndTheNamesCleaned()
        {
            for (int i = 0; i < 12; i++)
                Rez("Obj" + i + "￿", true);
            CountOverParcel();
            UUID parcel = Parcel().landData.GlobalID;

            OSD body = Caps(m_owner).LandGet("/x/details/" + parcel).Body;

            Assert.That(() => OSDParser.SerializeLLSDXmlString(body), Throws.Nothing);
            Assert.That(((OSDArray)((OSDMap)((OSDArray)((OSDMap)body)["parcels"])[0])["objects"]).Count, Is.LessThanOrEqualTo(ResourceCapsModule.ResourceCaps.MaxObjects));
        }

        [Test]
        public void TheLandRequestsShareAPerAgentBudget()
        {
            AgentRateLimiter limiter = new AgentRateLimiter();
            UUID parcel = Parcel().landData.GlobalID;
            for (int i = 0; i < ResourceCapsModule.ResourceCaps.ReadsPerMinute; i++)
                Assert.That(Caps(m_owner, limiter).Land(Post(parcel)).Status, Is.EqualTo(200));

            Assert.That(Caps(m_owner, limiter).Land(Post(parcel)).Status, Is.EqualTo(429));
            Assert.That(Caps(m_owner, limiter).LandGet("/x/details/" + parcel).Status, Is.EqualTo(429));
        }
    }
}
