using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Who may change a face's PBR material, asked of the region's real permissions module (handoff brief 17 stage d, ADR 0042 point 5): the request goes through <c>CanEditObject</c> with the modify right, as a
    /// texture edit does (<c>SceneGraph.UpdatePrimTexture</c>), so the answer is the module's: the owner who may modify, a friend who was given edit, a god where the grid has them, an attachment's wearer, and
    /// nobody else. (<see cref="ModifyMaterialParamsTests"/> replaces the permission handler with a lambda; these load the module the simulator loads.)
    /// </summary>
    [TestFixture]
    public class GltfMaterialPermissionTests
    {
        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
        private UUID m_owner;
        private UUID m_stranger;
        private int m_nextLocalId = 7300;

        [SetUp]
        public void Setup()
        {
            m_scene = SceneHelper.CreateFullScene(9375, 1000, 1000);
            m_profiles = ((TestCommunicationsManager)m_scene.CommsManager).Profiles;
            new SceneViewModule().AddRegion(m_scene);
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);
            m_owner = UUID.Random();
            m_stranger = UUID.Random();
            Present(m_owner);
            Present(m_stranger);

            // The blank material is the one asset every agent may name: this fixture is about who may change the object, not which assets.
            m_scene.CommsManager.AssetCache.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "blank", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(GltfMaterialValues.Default()),
            }, AssetRequestInfo.GenericNetRequest());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private void Present(UUID agent)
        {
            MockClientAPI client = new MockClientAPI { AgentId = agent, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = agent, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            m_scene.SceneContents.AddScenePresence(presence);
        }

        private SceneObjectGroup Rez(uint ownerMask = (uint)PermissionMask.All, bool attached = false)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Cube" };
            root.OwnerID = m_owner;
            root.OwnerMask = ownerMask;
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (attached)
                root.Shape.State = 1;
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private bool Applies(UUID agent, SceneObjectGroup group)
        {
            OSDMap entry = new OSDMap { ["object_id"] = OSD.FromUUID(group.UUID), ["side"] = OSD.FromInteger(0), ["asset_id"] = OSD.FromUUID(GltfMaterialDocument.BlankAssetId), ["gltf_json"] = OSD.FromString("") };
            string body = OSDParser.SerializeLLSDXmlString(new OSDArray { entry });

            new ModifyMaterialParamsModule.Handler(m_scene, agent).Handle(body, "/CAPS/x", string.Empty, null, new Response());

            return group.RootPart.Shape.GltfMaterials.Count == 1;
        }

        private sealed class Response : Halcyon.Framework.Servers.HttpServer.OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        [Test]
        public void TheOwnerWhoMayModifyAppliesAMaterial()
        {
            Assert.That(Applies(m_owner, Rez()), Is.True);
        }

        [Test]
        public void TheOwnerOfAnObjectThatIsNoModifyIsRefused()
        {
            Assert.That(Applies(m_owner, Rez((uint)PermissionMask.All & ~(uint)PermissionMask.Modify)), Is.False, "the texture edit's rule: no modify right, no change");
        }

        [Test]
        public void SomeoneWhoIsNotTheOwnerAndNobodysFriendIsRefused()
        {
            Assert.That(Applies(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditMayApplyAMaterial()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);
            Assert.That(Applies(m_stranger, Rez()), Is.True);
        }

        [Test]
        public void AFriendWhoWasNotGivenEditMayNot()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanSeeOnline);
            Assert.That(Applies(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditByAnotherOwnerMayNot()
        {
            m_profiles.SetFriendRights(m_stranger, UUID.Random(), (uint)FriendRights.CanModifyObjects);
            Assert.That(Applies(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditStillCannotChangeAnObjectThatIsNoModify()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);
            Assert.That(Applies(m_stranger, Rez((uint)PermissionMask.All & ~(uint)PermissionMask.Modify)), Is.False);
        }

        [Test]
        public void TheWearerOfAnAttachmentMayChangeItAndSomeoneElseMayNotEvenAFriendWithEdit()
        {
            SceneObjectGroup worn = Rez(attached: true);
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);

            Assert.That(Applies(m_stranger, worn), Is.False, "friends may not edit what an avatar wears");
            Assert.That(Applies(m_owner, worn), Is.True, "the wearer may");
        }

        [Test]
        public void AGodMayChangeAnyObject()
        {
            m_profiles.Set(m_stranger, 255);
            Assert.That(Applies(m_stranger, Rez()), Is.True);
        }

        [Test]
        public void AnAccountWithALowerGodLevelThanTheModuleRequiresMayNot()
        {
            m_profiles.Set(m_stranger, 100);
            Assert.That(Applies(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void ARefusedStrangerOnAnObjectTheyCanSeeChangesNothingOnAnyPrim()
        {
            SceneObjectGroup group = Rez();
            Applies(m_stranger, group);

            Assert.That(group.GetParts().All(p => p.Shape.GltfMaterials.Count == 0 && p.Shape.RenderMaterials.GetOverrides().Count == 0), Is.True);
        }
    }
}
