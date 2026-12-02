using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <c>ModifyMaterialParams</c> (handoff brief 17 stage d, ADR 0042 point 5): the body a viewer posts (an LLSD XML array of <c>{ object_id, side, asset_id?, gltf_json? }</c>), each entry checked and applied on its
    /// own in order, the whole request refused over 255 entries (400) or over the agent's per-minute count (429), the one answer, and a refused entry's re-send to the asker alone. The permission here is the
    /// test's own lambda (the owner edits, nobody else); the real permissions module is <see cref="GltfMaterialPermissionTests"/>.
    /// </summary>
    [TestFixture]
    public class ModifyMaterialParamsTests
    {
        private const int MaterialInvType = 26;

        private Scene m_scene;
        private BaseHttpServer m_server;
        private readonly UUID m_owner = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private int m_nextLocalId = 7100;

        [SetUp]
        public void SetUp()
        {
            Make(null);
        }

        private void Make(Action<IConfigSource> configure)
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = SceneHelper.CreateFullScene(9374, 1000, 1000, null, null, configure);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            new SceneViewModule().AddRegion(m_scene);
            m_clients.Clear();
            m_presences.Clear();
            m_scene.Permissions.OnEditObject += (objectId, editorId, scene, mask) =>
            {
                SceneObjectGroup group = scene.SceneContents.GetGroupByPrim(objectId);
                return group != null && group.OwnerID == editorId;
            };
            Viewer(m_owner);
            Viewer(m_stranger);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        // ---- the world

        private SceneObjectGroup Rez(UUID owner, int children = 0, Action<PrimitiveBaseShape> shape = null)
        {
            PrimitiveBaseShape rootShape = PrimitiveBaseShape.CreateBox();
            shape?.Invoke(rootShape);
            SceneObjectPart root = new SceneObjectPart(owner, rootShape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "root", OwnerID = owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
                group.AddPart(new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i, OwnerID = owner });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static byte[] MaterialBytes(float metallic = 0.5f)
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":" + metallic.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            return GltfMaterialDocument.ToAssetBytes(values);
        }

        /// <summary>A stored, checked material.</summary>
        private UUID StoreMaterial(float metallic = 0.5f, sbyte type = (sbyte)AssetType.Material)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = type, Data = MaterialBytes(metallic) };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        /// <summary>A stored, checked material that the object's contents hold (the right the viewer gives an agent when it puts a material that is not free into the object).</summary>
        private UUID Held(SceneObjectGroup group, float metallic = 0.5f)
        {
            UUID asset = StoreMaterial(metallic);
            HoldItem(group.RootPart, asset);
            return asset;
        }

        private static void HoldItem(SceneObjectPart part, UUID asset)
        {
            part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "material", Type = (int)AssetType.Material, InvType = MaterialInvType, AssetID = asset,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            }, false, false);
        }

        private const string OverrideJson = "{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":0.25}}]}";

        // ---- the request

        private static OSDMap Entry(UUID obj, int side, UUID? asset = null, string json = null)
        {
            OSDMap entry = new OSDMap { ["object_id"] = OSD.FromUUID(obj), ["side"] = OSD.FromInteger(side) };
            if (asset.HasValue)
                entry["asset_id"] = OSD.FromUUID(asset.Value);
            if (json != null)
                entry["gltf_json"] = OSD.FromString(json);
            return entry;
        }

        private static string Body(IEnumerable<OSDMap> entries)
        {
            OSDArray array = new OSDArray();
            foreach (OSDMap entry in entries)
                array.Add(entry);
            return OSDParser.SerializeLLSDXmlString(array);
        }

        private sealed class FakeResponse : OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        private (int Status, OSDMap Answer) Post(UUID agent, string body, ModifyMaterialParamsModule.Handler handler = null)
        {
            handler = handler ?? new ModifyMaterialParamsModule.Handler(m_scene, agent);
            FakeResponse response = new FakeResponse();
            string text = handler.Handle(body, "/CAPS/x", string.Empty, null, response);
            return (response.StatusCode, string.IsNullOrEmpty(text) ? null : (OSDMap)OSDParser.DeserializeLLSDXml(text));
        }

        private (int Status, OSDMap Answer) Post(UUID agent, params OSDMap[] entries)
        {
            return Post(agent, Body(entries));
        }

        private static string Faces(SceneObjectPart part)
        {
            return string.Join(",", part.Shape.GltfMaterials.Select(m => m.Face + ":" + m.Asset.ToString().Substring(0, 8)));
        }

        // ---- viewers

        private ScenePresence Present(MockClientAPI client)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();
        private readonly Dictionary<UUID, ScenePresence> m_presences = new Dictionary<UUID, ScenePresence>();

        /// <summary>The viewer of an agent in the region (made on first use): a second call for the same agent is the same viewer, sent more parts.</summary>
        private MockClientAPI Viewer(UUID? id = null, params SceneObjectPart[] seen)
        {
            UUID agent = id ?? UUID.Random();
            if (!m_clients.TryGetValue(agent, out MockClientAPI client))
            {
                m_clients[agent] = client = new MockClientAPI { AgentId = agent, Scene = m_scene };
                m_presences[agent] = Present(client);
            }
            ScenePresence presence = m_presences[agent];
            foreach (SceneObjectPart part in seen)
                presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate);
            client.PrimitivesSent.Clear();
            return client;
        }

        // ==== a good request

        [Test]
        public void AMaterialIsAppliedToAFaceAndTheAnswerIsSuccess()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            (int status, OSDMap answer) = Post(m_owner, Entry(group.UUID, 2, asset, ""));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer["success"].AsBoolean(), Is.True, answer.ToString());
            Assert.That(group.RootPart.Shape.GltfMaterials.Select(m => (m.Face, m.Asset)), Is.EqualTo(new[] { ((byte)2, asset) }));
        }

        [Test]
        public void SideMinusOneAppliesToEveryFace()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            (_, OSDMap answer) = Post(m_owner, Entry(group.UUID, -1, asset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.True);
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(6));
        }

        [Test]
        public void TheOverrideGivenWithTheMaterialIsReadByTheCheckerAndStoredAsTheFacesOverride()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            Post(m_owner, Entry(group.UUID, 1, asset, OverrideJson));

            GltfOverride stored = group.RootPart.Shape.RenderMaterials.GetOverride(1);
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored.Metallic, Is.EqualTo(0.25f));
        }

        [Test]
        public void AnOverrideAloneReplacesTheFacesOverrideAndAnEmptyStringClearsIt()
        {
            SceneObjectGroup group = Rez(m_owner);
            Post(m_owner, Entry(group.UUID, 1, Held(group), "{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"roughnessFactor\":0.5}}]}"));

            (_, OSDMap set) = Post(m_owner, Entry(group.UUID, 1, null, OverrideJson));
            Assert.That(set["success"].AsBoolean(), Is.True, set.ToString());
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(1).Metallic, Is.EqualTo(0.25f));
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverride(1).Roughness, Is.Null, "replaced whole");

            (_, OSDMap cleared) = Post(m_owner, Entry(group.UUID, 1, null, ""));
            Assert.That(cleared["success"].AsBoolean(), Is.True);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
            Assert.That(Faces(group.RootPart), Is.Not.Empty, "the material stays");
        }

        [Test]
        public void ANullAssetRemovesTheMaterialAndItsOverride()
        {
            SceneObjectGroup group = Rez(m_owner);
            Post(m_owner, Entry(group.UUID, 0, Held(group), OverrideJson));

            (_, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, UUID.Zero, ""));

            Assert.That(answer["success"].AsBoolean(), Is.True);
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        [Test]
        public void AMaterialIsAppliedToAChildPrimByItsOwnIdAndAnAssetTheLinksetHoldsInAnyPrimIsEnough()
        {
            SceneObjectGroup group = Rez(m_owner, children: 1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            UUID asset = Held(group);   // the item is in the root; the child names the asset

            (_, OSDMap answer) = Post(m_owner, Entry(child.UUID, 4, asset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.True, answer.ToString());
            Assert.That(Faces(child), Does.StartWith("4:"));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        // ==== each entry on its own

        [Test]
        public void ARefusedEntryDoesNotStopTheOnesAroundItAndTheAnswerIsOneFixedPhrase()
        {
            SceneObjectGroup mine = Rez(m_owner);
            SceneObjectGroup theirs = Rez(m_stranger);
            UUID asset = Held(mine);

            (int status, OSDMap answer) = Post(m_owner,
                Entry(UUID.Random(), 0, asset, ""),   // no such object
                Entry(mine.UUID, 0, asset, ""),   // fine
                Entry(theirs.UUID, 0, asset, ""),   // not the agent's to edit
                Entry(mine.UUID, 9, asset, ""),   // no such face
                Entry(mine.UUID, 3, asset, ""));   // fine

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(answer["message"].AsString(), Is.Not.Empty);
            Assert.That(Faces(mine.RootPart), Is.EqualTo(asset.ToString().Substring(0, 8).Insert(0, "0:") + "," + asset.ToString().Substring(0, 8).Insert(0, "3:")));
            Assert.That(theirs.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void TheMessageNeverEchoesTheRequestsOwnText()
        {
            SceneObjectGroup mine = Rez(m_owner);
            UUID secretObject = UUID.Random();
            string document = "{\"hostile-marker-text\": 1, \"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}]}";

            foreach (OSDMap entry in new[] { Entry(secretObject, 0, UUID.Random(), ""), Entry(mine.UUID, 0, UUID.Random(), document), Entry(mine.UUID, 77, UUID.Zero, ""), Entry(mine.UUID, 0, UUID.Zero, document) })
            {
                (_, OSDMap answer) = Post(m_owner, entry);
                Assert.That(answer["success"].AsBoolean(), Is.False);
                Assert.That(answer["message"].AsString(), Does.Not.Contain("hostile-marker-text").And.Not.Contain(secretObject.ToString()).And.Not.Contain("data:image"));
            }
        }

        [TestCase("object_id", TestName = "AnEntryWithNoObjectIsRefused")]
        [TestCase("side", TestName = "AnEntryWithNoSideIsRefused")]
        public void AnEntryMissingAKeyIsRefusedAndTheRestAreApplied(string missing)
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            OSDMap bad = Entry(group.UUID, 1, asset, "");
            bad.Remove(missing);

            (_, OSDMap answer) = Post(m_owner, bad, Entry(group.UUID, 2, asset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(Faces(group.RootPart), Does.StartWith("2:"), "the good entry was applied; the bad one was not");
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(1));
        }

        [Test]
        public void AnEntryThatAsksForNothingOrWithTheWrongTypesIsRefused()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            OSDMap noAction = Entry(group.UUID, 0);   // neither asset_id nor gltf_json
            OSDMap sideAsText = Entry(group.UUID, 0, asset, "");
            sideAsText["side"] = OSD.FromString("1");
            OSDMap assetAsText = Entry(group.UUID, 1, null, "");
            assetAsText["asset_id"] = OSD.FromString(asset.ToString());
            OSDMap jsonAsNumber = Entry(group.UUID, 2, asset);
            jsonAsNumber["gltf_json"] = OSD.FromInteger(5);

            foreach (OSDMap entry in new[] { noAction, sideAsText, assetAsText, jsonAsNumber })
            {
                (int status, OSDMap answer) = Post(m_owner, entry);
                Assert.That(status, Is.EqualTo(200));
                Assert.That(answer["success"].AsBoolean(), Is.False);
            }
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AnEntryThatIsNotAMapIsRefusedAndTheOthersAreStillApplied()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            OSDArray array = new OSDArray { OSD.FromInteger(5), Entry(group.UUID, 1, asset, ""), OSD.FromString("x") };

            (_, OSDMap answer) = Post(m_owner, OSDParser.SerializeLLSDXmlString(array));

            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(1));
        }

        [TestCase("this is not llsd", TestName = "ABodyThatIsNotLlsdIs400")]
        [TestCase("", TestName = "AnEmptyBodyIs400")]
        [TestCase("<llsd><map><key>side</key><integer>1</integer></map></llsd>", TestName = "ABodyThatIsAMapAndNotAnArrayIs400")]
        [TestCase("<llsd><integer>5</integer></llsd>", TestName = "ABodyThatIsAScalarIs400")]
        [TestCase("<?xml version=\"1.0\"?><!DOCTYPE llsd [<!ENTITY a \"aaaa\">]><llsd><array><map><key>side</key><string>&a;</string></map></array></llsd>", TestName = "ABodyWithADoctypeAndEntityIs400BeforeAnyParserReadsIt")]
        [TestCase("[ {'side':i1} ]", TestName = "ABodyInNotationIs400BecauseTheViewerPostsXml")]
        public void ABodyThatIsNotAnArrayOfEntriesIsRefusedWith400(string body)
        {
            (int status, OSDMap answer) = Post(m_owner, body);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(answer["success"].AsBoolean(), Is.False);
        }

        [Test]
        public void AnEmptyArrayIsSuccessAndCostsNothing()
        {
            (int status, OSDMap answer) = Post(m_owner, Body(new OSDMap[0]));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer["success"].AsBoolean(), Is.True);
        }

        // ==== who may

        [Test]
        public void AStrangerIsRefusedOnSomeoneElsesObjectNothingChangesAndTheStrangersViewerIsSentThePrimAsItIs()
        {
            SceneObjectGroup theirs = Rez(m_owner);
            UUID asset = Held(theirs);
            MockClientAPI stranger = Viewer(m_stranger, theirs.RootPart);
            MockClientAPI owner = Viewer(m_owner, theirs.RootPart);
            MockClientAPI bystander = Viewer(null, theirs.RootPart);

            (_, OSDMap answer) = Post(m_stranger, Entry(theirs.UUID, 0, asset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(theirs.RootPart.Shape.GltfMaterials, Is.Empty);
            Assert.That(stranger.PrimitivesSent.Count, Is.EqualTo(1), "the stranger's viewer predicted a change: it is sent the prim as it is");
            Assert.That(owner.PrimitivesSent, Is.Empty, "no one else is sent anything for a refused entry");
            Assert.That(bystander.PrimitivesSent, Is.Empty);
        }

        [Test]
        public void AnAppliedEntryIsSentToNoOneByTheHandlerItselfAndOnlyRefusedOnesAreSentBack()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            MockClientAPI owner = Viewer(m_owner, group.RootPart);

            Post(m_owner, Entry(group.UUID, 0, asset, ""));
            Assert.That(owner.PrimitivesSent, Is.Empty, "the scene's own update loop tells the viewers of a change; the handler sends nothing for an applied entry");

            Post(m_owner, Entry(group.UUID, 20, asset, ""));
            Assert.That(owner.PrimitivesSent.Count, Is.EqualTo(1), "a refused entry puts the asker's prediction back");
        }

        [Test]
        public void ARefusalForAnObjectThatDoesNotExistSendsNothingToAnyone()
        {
            MockClientAPI asker = Viewer(m_owner);

            Post(m_owner, Entry(UUID.Random(), 0, UUID.Random(), ""));

            Assert.That(asker.PrimitivesSent, Is.Empty);
        }

        [Test]
        public void AnAgentWhoIsNotStandingInTheRegionIsRefusedWholeEvenWhereThePermissionSaysYes()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            m_scene.SceneContents.RemoveScenePresence(m_owner);   // the owner's capability outlives the avatar for a moment

            (int status, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, asset, ""));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AChildAgentOfTheRegionIsRefusedToo()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            m_presences[m_owner].IsChildAgent = true;

            (int status, _) = Post(m_owner, Entry(group.UUID, 0, asset, ""));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        // ==== which assets

        [Test]
        public void TheMaterialOfAnotherResidentsObjectThatIsInNoItemOfMineIsRefused()
        {
            SceneObjectGroup theirs = Rez(m_stranger);
            UUID theirAsset = Held(theirs);
            theirs.RootPart.Shape.SetGltfMaterial(0, theirAsset);
            SceneObjectGroup mine = Rez(m_owner);

            (_, OSDMap answer) = Post(m_owner, Entry(mine.UUID, 0, theirAsset, ""), Entry(mine.UUID, 1, theirAsset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.False, "an asset id seen in someone's object is not a right");
            Assert.That(mine.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AnAssetAFaceOfTheSameLinksetAlreadyHasMayBeCopiedToAnotherFaceAndAnAssetOfNoRuleCannot()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            Post(m_owner, Entry(group.UUID, 0, asset, ""));
            group.RootPart.Inventory.RemoveInventoryItem(group.RootPart.Inventory.GetInventoryList().First());   // the contents no longer hold it: the face does

            (_, OSDMap copy) = Post(m_owner, Entry(group.UUID, 5, asset, ""));

            Assert.That(copy["success"].AsBoolean(), Is.True, copy.ToString());
            Assert.That(group.RootPart.Shape.GltfMaterials.Count, Is.EqualTo(2));
        }

        [Test]
        public void TheMessageIsTheSameWhetherTheAssetIsNotStoredNotAMaterialOrFailsTheChecker()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID notStored = UUID.Random();
            UUID notAMaterial = StoreMaterial(0.5f, (sbyte)AssetType.Notecard);
            HoldItem(group.RootPart, notStored);
            HoldItem(group.RootPart, notAMaterial);
            UUID failing = UUID.Random();
            HoldItem(group.RootPart, failing);
            typeof(AssetStore).GetMethod("Store", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_scene.CommsManager.AssetCache,
                new object[] { new AssetBase { FullID = failing, Name = "old", Type = (sbyte)AssetType.Material, Data = System.Text.Encoding.ASCII.GetBytes("stored before the check") } });

            string[] messages = new[] { notStored, notAMaterial, failing }.Select(asset => Post(m_owner, Entry(group.UUID, 0, asset, ""))).Select(p => p.Answer["message"].AsString()).ToArray();

            Assert.That(messages.Distinct().Count(), Is.EqualTo(1), "a refusal does not say whether an id exists, is the wrong type or is a document that fails: " + string.Join(" | ", messages));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void AnItemThatArrivesInTheContentsHalfASecondAfterTheRequestIsAccepted()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = StoreMaterial();
            Task arrival = Task.Run(async () => { await Task.Delay(500); HoldItem(group.RootPart, asset); });
            Stopwatch clock = Stopwatch.StartNew();

            (_, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, asset, ""));

            Assert.That(answer["success"].AsBoolean(), Is.True, answer.ToString());
            Assert.That(clock.ElapsedMilliseconds, Is.InRange(400, 1500));
            arrival.Wait();
        }

        [Test]
        public void AnItemThatNeverArrivesIsRefusedWithinAboutTwoSecondsAndTwoEntriesWaitingCostOneWait()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = StoreMaterial();
            Stopwatch clock = Stopwatch.StartNew();

            (_, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, asset, ""), Entry(group.UUID, 1, asset, ""), Entry(group.UUID, 2, StoreMaterial(), ""));

            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(clock.ElapsedMilliseconds, Is.InRange(1800, 3200), "two seconds in all");
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void WhileOneRequestOfAnAgentWaitsASecondOfItsThatWouldWaitIsRefusedAtOnceAndAnotherAgentsStillWaits()
        {
            SceneObjectGroup mine = Rez(m_owner);
            SceneObjectGroup strangers = Rez(m_stranger);
            UUID asset = StoreMaterial();
            Task<(int Status, OSDMap Answer)> first = Task.Run(() => Post(m_owner, Entry(mine.UUID, 0, asset, "")));
            Thread.Sleep(300);   // it is waiting for an item that never comes

            Stopwatch clock = Stopwatch.StartNew();
            (int status, OSDMap refused) = Post(m_owner, Entry(mine.UUID, 1, asset, ""));
            long refusedAfter = clock.ElapsedMilliseconds;
            Task<(int Status, OSDMap Answer)> other = Task.Run(() => Post(m_stranger, Entry(strangers.UUID, 0, asset, "")));
            Thread.Sleep(300);

            Assert.That(refused["success"].AsBoolean(), Is.False);
            Assert.That(refused["message"].AsString(), Is.EqualTo("That material cannot be used."), "as if the item never came");
            Assert.That(refusedAfter, Is.LessThan(100), "refused at once, not after the grace");
            Assert.That(other.IsCompleted, Is.False, "another agent's request is still waiting for its item");
            Assert.That(first.Wait(5000) && other.Wait(5000), Is.True);
            Assert.That(m_scene.GltfMaterials.TryEnterWait(m_owner), Is.True, "and both left the gate: the agent may wait again");
        }

        // ==== the document

        [Test]
        public void AnOverrideThatFailsTheCheckerRefusesTheEntryAndAppliesNothingOfIt()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            string hostile = "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}";

            (_, OSDMap withMaterial) = Post(m_owner, Entry(group.UUID, 0, asset, hostile));
            Assert.That(withMaterial["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty, "the material is not applied without its override: the entry is refused whole");

            Post(m_owner, Entry(group.UUID, 0, asset, ""));
            (_, OSDMap alone) = Post(m_owner, Entry(group.UUID, 0, null, hostile));
            Assert.That(alone["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.RenderMaterials.GetOverrides(), Is.Empty);
        }

        [Test]
        public void AnOverrideOverTheCheckersSizeLimitIsRefused()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);
            string big = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"" + new string('a', 9000) + "\"}}";

            (_, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, asset, big));

            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        [Test]
        public void ATextFarBeyondTheCheckersLimitRefusesTheRequestAtTheGuard()
        {
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            (int status, _) = Post(m_owner, Entry(group.UUID, 0, asset, new string('a', 20000)));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty);
        }

        // ==== the bounds

        [Test]
        public void TwoHundredFiftyFiveEntriesAreAppliedAndTwoHundredFiftySixAreRefusedWholeWith400()
        {
            SceneObjectGroup group = Rez(m_owner, children: 254);   // 255 prims
            UUID asset = Held(group);
            List<SceneObjectPart> parts = group.GetParts().ToList();
            Assert.That(parts.Count, Is.EqualTo(255));

            (int ok, OSDMap applied) = Post(m_owner, Body(parts.Select(p => Entry(p.UUID, 0, asset, ""))));
            Assert.That(ok, Is.EqualTo(200));
            Assert.That(applied["success"].AsBoolean(), Is.True, applied.ToString());
            Assert.That(parts.All(p => p.Shape.GltfMaterials.Count == 1), Is.True, "255 entries, all applied");

            foreach (SceneObjectPart part in parts)
                part.Shape.ClearGltfMaterials();
            (int status, OSDMap refused) = Post(m_owner, Body(parts.Select(p => Entry(p.UUID, 0, asset, "")).Append(Entry(parts[0].UUID, 1, asset, ""))));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(refused["success"].AsBoolean(), Is.False);
            Assert.That(parts.All(p => p.Shape.GltfMaterials.Count == 0), Is.True, "256 entries: nothing is applied, not even the first 255");
        }

        // Changed on purpose (brief 17 review, finding 5): this was "...ATooLongRequestIsNotCountedAgainstTheAgent". Every request now costs at least one entry, taken before the body is read, so a request over the
        // entry limit is counted as one, not as nothing.
        [Test]
        public void TheEntryLimitIsTheOperatorsAndATooLongRequestIsCountedAsOne()
        {
            Make(config => { { IConfig pbr = config.AddConfig("PbrMaterials"); pbr.Set("MaxUpdatesPerRequest", 3); pbr.Set("UpdatesPerAgentPerMinute", 5); } });
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            (int over, _) = Post(m_owner, Entry(group.UUID, 0, asset, ""), Entry(group.UUID, 1, asset, ""), Entry(group.UUID, 2, asset, ""), Entry(group.UUID, 3, asset, ""));
            (int fits, OSDMap answer) = Post(m_owner, Entry(group.UUID, 0, asset, ""), Entry(group.UUID, 1, asset, ""), Entry(group.UUID, 2, asset, ""));
            (int one, _) = Post(m_owner, Entry(group.UUID, 4, asset, ""));
            (int full, _) = Post(m_owner, Entry(group.UUID, 5, asset, ""));

            Assert.That(over, Is.EqualTo(400));
            Assert.That(fits, Is.EqualTo(200), "the long request cost one, not four: one and three are four of five");
            Assert.That(answer["success"].AsBoolean(), Is.True);
            Assert.That(one, Is.EqualTo(200), "five of five");
            Assert.That(full, Is.EqualTo(429));
        }

        [Test]
        public void EveryRequestCostsAtLeastOneEntryAnEmptyOneIncluded()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 3); });
            SceneObjectGroup group = Rez(m_owner);

            for (int i = 0; i < 3; i++)
                Assert.That(Post(m_owner, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><array></array></llsd>").Status, Is.EqualTo(200), "an empty array is a request: " + i);

            Assert.That(Post(m_owner, Entry(group.UUID, 0, UUID.Zero, "")).Status, Is.EqualTo(429), "three empty requests used the three");
        }

        [Test]
        public void ARequestTheGuardRefusesIsCountedAsOne()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 2); });
            SceneObjectGroup group = Rez(m_owner);

            Assert.That(Post(m_owner, "this is not llsd").Status, Is.EqualTo(400));
            Assert.That(Post(m_owner, Entry(group.UUID, 0, UUID.Zero, "")).Status, Is.EqualTo(200), "one used, one left");
            Assert.That(Post(m_owner, Entry(group.UUID, 0, UUID.Zero, "")).Status, Is.EqualTo(429));
        }

        [Test]
        public void AnAgentOverItsLimitIsRefusedWith429BeforeTheBodyIsRead()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 1); });
            Rez(m_owner);
            Post(m_owner, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><array></array></llsd>");

            (int status, OSDMap answer) = Post(m_owner, "this is not llsd, and is never parsed");

            Assert.That(status, Is.EqualTo(429), "the limit is asked first: a body that would be a 400 is not looked at");
            Assert.That(answer["success"].AsBoolean(), Is.False);
        }

        [Test]
        public void TheRateLimitCountsEntriesNotRequestsAndRefusesAWholeRequestWith429()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 10); });
            SceneObjectGroup group = Rez(m_owner);
            UUID asset = Held(group);

            (int first, OSDMap one) = Post(m_owner, Enumerable.Range(0, 6).Select(i => Entry(group.UUID, i, asset, "")).ToArray());
            Assert.That(first, Is.EqualTo(200));
            Assert.That(one["success"].AsBoolean(), Is.True);

            foreach (SceneObjectPart part in group.GetParts())
                part.Shape.ClearGltfMaterials();
            (int second, OSDMap over) = Post(m_owner, Enumerable.Range(0, 6).Select(i => Entry(group.UUID, i, asset, "")).ToArray());
            Assert.That(second, Is.EqualTo(429), "six more is twelve of ten");   // (its first entry is taken before the body is read, so it costs one)
            Assert.That(over["success"].AsBoolean(), Is.False);
            Assert.That(group.RootPart.Shape.GltfMaterials, Is.Empty, "nothing applied");

            // Changed with finding 5: the refused request cost its one entry (taken before its body was read; the rest was refused whole), so the window holds seven and three more make exactly ten.
            (int third, OSDMap fits) = Post(m_owner, Enumerable.Range(0, 3).Select(i => Entry(group.UUID, i, asset, "")).ToArray());
            Assert.That(third, Is.EqualTo(200), "the refused request cost one, the rest of it was refused whole: three make exactly ten");
            Assert.That(fits["success"].AsBoolean(), Is.True);

            (int fourth, _) = Post(m_owner, Entry(group.UUID, 5, asset, ""));
            Assert.That(fourth, Is.EqualTo(429), "the window is full");
        }

        [Test]
        public void TheLimitIsPerAgentOnePersonsFloodDoesNotLimitAnother()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 2); });
            SceneObjectGroup mine = Rez(m_owner);
            SceneObjectGroup theirs = Rez(m_stranger);
            UUID mineAsset = Held(mine);
            UUID theirAsset = Held(theirs);

            Post(m_owner, Entry(mine.UUID, 0, mineAsset, ""), Entry(mine.UUID, 1, mineAsset, ""));
            Assert.That(Post(m_owner, Entry(mine.UUID, 2, mineAsset, "")).Status, Is.EqualTo(429));
            Assert.That(Post(m_stranger, Entry(theirs.UUID, 0, theirAsset, "")).Status, Is.EqualTo(200));
        }

        [Test]
        public void ARefusedEntryStillCountsAgainstTheLimitAsAnEntryOfTheRequest()
        {
            Make(config => { config.AddConfig("PbrMaterials").Set("UpdatesPerAgentPerMinute", 3); });
            SceneObjectGroup group = Rez(m_owner);

            Post(m_owner, Entry(UUID.Random(), 0, UUID.Zero, ""), Entry(UUID.Random(), 0, UUID.Zero, ""), Entry(UUID.Random(), 0, UUID.Zero, ""));

            Assert.That(Post(m_owner, Entry(group.UUID, 0, UUID.Zero, "")).Status, Is.EqualTo(429), "a flood of refused entries is a flood all the same");
        }

        // ==== the capability

        [Test]
        public void TheCapabilityIsAPostOnlyHandlerBoundedTo3MiB()
        {
            Caps caps = new Caps(m_server, "agentcaps" + Guid.NewGuid().ToString("N"), m_owner, "localhost");
            ModifyMaterialParamsModule.RegisterCaps(m_scene, m_owner, caps);

            RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers["ModifyMaterialParams"].RequestHandler;

            Assert.That(handler.HttpMethod, Is.EqualTo("POST"));
            Assert.That(handler.MaxRequestBytes, Is.EqualTo(3 * 1024 * 1024), "255 entries of the largest override, quotes escaped, and room for their keys");
        }

        [Test]
        public void TheRequestBoundHoldsTheLargestRequestAViewerCanMake()
        {
            // 255 entries, each with an 8 KiB override whose every character is escaped in LLSD XML (a quote is six bytes).
            string worst = new string('"', 8 * 1024);
            OSDArray array = new OSDArray();
            for (int i = 0; i < 255; i++)
                array.Add(Entry(UUID.Random(), 0, UUID.Random(), worst));

            Assert.That(OSDParser.SerializeLLSDXmlString(array).Length, Is.LessThan(ModifyMaterialParamsModule.MaxRequestBytes));
        }
    }
}
