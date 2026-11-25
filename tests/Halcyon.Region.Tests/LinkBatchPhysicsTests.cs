using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 85 item 1 on the region's side: a viewer's link of many prims, and a script's llCreateLink of a group of many, make the physics engine work the root's mass out once, not after every
    /// prim (the cost of a link of N prims was N times the size of the set so far). The engine's own equality tests, a batch against one by one, are in the physics tests.
    /// </summary>
    [TestFixture]
    public class LinkBatchPhysicsTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void Setup()
        {
            m_scene = SceneHelper.CreateFullScene(19261, 1000, 1000);
            m_owner = UUID.Random();
            m_scene.Permissions.OnEditObject += (objectId, editorId, scene, mask) =>
            {
                SceneObjectGroup group = scene.SceneContents.GetGroupByPrim(objectId);
                return group != null && group.OwnerID == editorId;
            };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Box(int index, int extraParts = 0)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(100f + index % 10 * 0.5f, 100f + index / 10 % 10 * 0.5f, 40f + index / 100 * 0.5f), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "box" + index;
            root.OwnerID = m_owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < extraParts; i++)
            {
                PrimitiveBaseShape childShape = PrimitiveBaseShape.CreateBox();
                childShape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
                SceneObjectPart child = new SceneObjectPart(m_owner, childShape, new Vector3(root.GroupPosition.X, root.GroupPosition.Y, 60f + i * 0.5f), Quaternion.Identity, Vector3.Zero, false);
                child.Name = "part" + index + "_" + i;
                child.OwnerID = m_owner;
                group.AddPart(child);
            }

            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private void WaitForChildren(JoltPrim root, int children)
        {
            for (int i = 0; i < 6000; i++)
            {
                if (root.ChildShapes.Count >= children) break;
                Thread.Sleep(5);
            }

            Assert.That(root.ChildShapes.Count, Is.EqualTo(children), "the children were not all linked in the engine");

            // the commands for the root, all behind the links, have run once this answers
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)m_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene => done.Set()));
                Assert.That(done.Wait(10000), Is.True);
            }
        }

        [Test]
        public void AViewersLinkOfManyPrimsWorksTheRootsMassOutOnce()
        {
            SceneObjectGroup root = Box(0);
            List<SceneObjectGroup> children = Enumerable.Range(1, 40).Select(i => Box(i)).ToList();
            JoltPrim physics = root.RootPart.PhysActor;
            Assert.That(physics, Is.Not.Null, "the test scene gives the prim a body");
            WaitForChildren(physics, 0);
            int before = physics.InertiaRecalculations;

            MockClientAPI viewer = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            m_scene.SceneGraph.LinkObjects(viewer, root.RootPart.LocalId, children.Select(c => c.RootPart.LocalId).ToList());
            WaitForChildren(physics, 40);

            Assert.That(root.PartCount, Is.EqualTo(41));
            Assert.That(physics.InertiaRecalculations - before, Is.EqualTo(1), "one recalculation for the 40 prims of the link");
        }

        [Test]
        public void ALinkOfAGroupOfManyPrimsByAScriptWorksTheRootsMassOutOnce()
        {
            SceneObjectGroup first = Box(0);
            SceneObjectGroup second = Box(1, 12);
            JoltPrim physics = first.RootPart.PhysActor;
            WaitForChildren(physics, 0);
            int before = physics.InertiaRecalculations;

            first.LinkOtherGroupPrimsToThisGroup(second);
            WaitForChildren(physics, 13);

            Assert.That(first.PartCount, Is.EqualTo(14));
            Assert.That(physics.InertiaRecalculations - before, Is.EqualTo(1), "one recalculation for the 13 prims of the other group");
        }
    }
}
