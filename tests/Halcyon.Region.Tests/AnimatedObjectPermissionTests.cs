using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Who may mark an object animated, asked of the region's real permissions module (handoff brief 15 session 2, review finding 9): the request goes through
    /// <c>CanEditObject</c> with the modify right, so the answer is the module's: the owner who may modify, a friend who was given edit, a god, and nobody else. (The tests of the
    /// service replace the permission handler with a lambda; these load the module the simulator loads.)
    /// </summary>
    [TestFixture]
    public class AnimatedObjectPermissionTests
    {
        private static readonly byte[] On = { 1, 0, 0, 0 };
        private static readonly byte[] Off = { 0, 0, 0, 0 };

        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
        private UUID m_owner;
        private UUID m_stranger;
        private int m_nextLocalId = 7000;

        [SetUp]
        public void Setup()
        {
            m_scene = SceneHelper.CreateFullScene(19261, 1000, 1000);
            m_profiles = ((TestCommunicationsManager)m_scene.CommsManager).Profiles;
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);
            m_owner = UUID.Random();
            m_stranger = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Rez(uint ownerMask = (uint)PermissionMask.All, bool attached = false)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SculptEntry = true;
            shape.SculptType = (byte)SculptType.Mesh;
            shape.VertexCount = 300;
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Pet";
            root.OwnerID = m_owner;
            root.OwnerMask = ownerMask;
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (attached)
                root.Shape.State = 1;
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private bool Marks(UUID agent, SceneObjectGroup group)
        {
            m_scene.SceneContents.UpdateExtraParam(agent, group.RootPart.LocalId, PrimitiveBaseShape.ExtendedMeshParamType, true, On);
            return group.RootPart.Shape.AnimatedMeshEnabled;
        }

        [Test]
        public void TheOwnerWhoMayModifyMarksTheObject()
        {
            Assert.That(Marks(m_owner, Rez()), Is.True);
        }

        [Test]
        public void TheOwnerOfAnObjectThatIsNoModifyIsRefused()
        {
            Assert.That(Marks(m_owner, Rez((uint)PermissionMask.All & ~(uint)PermissionMask.Modify)), Is.False);
        }

        [Test]
        public void SomeoneWhoIsNotTheOwnerAndNobodysFriendIsRefused()
        {
            Assert.That(Marks(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void SomeoneWhoIsNotTheOwnerCannotTakeTheMarkOffEither()
        {
            SceneObjectGroup group = Rez();
            Assert.That(Marks(m_owner, group), Is.True);

            m_scene.SceneContents.UpdateExtraParam(m_stranger, group.RootPart.LocalId, PrimitiveBaseShape.ExtendedMeshParamType, true, Off);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void AnAttachmentOfAnotherAvatarIsRefusedEvenToAFriendWithEdit()
        {
            SceneObjectGroup worn = Rez(attached: true);
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);

            Assert.That(Marks(m_stranger, worn), Is.False, "friends may not edit what an avatar wears");
            Assert.That(Marks(m_owner, worn), Is.True, "the wearer may");
        }

        [Test]
        public void AGodMayMarkAnyObject()
        {
            m_profiles.Set(m_stranger, 255);
            Assert.That(Marks(m_stranger, Rez()), Is.True);
        }

        [Test]
        public void AccountWithALowerGodLevelThanTheModuleRequiresMayNot()
        {
            m_profiles.Set(m_stranger, 100);
            Assert.That(Marks(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditMayMarkTheObject()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);
            Assert.That(Marks(m_stranger, Rez()), Is.True);
        }

        [Test]
        public void AFriendWhoWasNotGivenEditMayNot()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanSeeOnline);
            Assert.That(Marks(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditByAnotherOwnerMayNot()
        {
            m_profiles.SetFriendRights(m_stranger, UUID.Random(), (uint)FriendRights.CanModifyObjects);
            Assert.That(Marks(m_stranger, Rez()), Is.False);
        }

        [Test]
        public void AFriendGivenEditStillCannotMarkAnObjectThatIsNoModify()
        {
            m_profiles.SetFriendRights(m_stranger, m_owner, (uint)FriendRights.CanModifyObjects);
            Assert.That(Marks(m_stranger, Rez((uint)PermissionMask.All & ~(uint)PermissionMask.Modify)), Is.False);
        }
    }
}
