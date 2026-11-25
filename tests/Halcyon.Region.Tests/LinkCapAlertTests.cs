using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 85 item 3 on the region's side: a physical object linked past the 256-hull cap stays physical (its children past the cap are in the link set and out of the body), and its owner hears of it
    /// once per link, with the count, and the group's physical flag says what the engine does (the old handler cleared the flag and told the engine nothing, so a body that fell was ticked as not
    /// physical). Making a set that is too complex physical is still refused whole, and that does clear the flag.
    /// </summary>
    [TestFixture]
    public class LinkCapAlertTests
    {
        private Scene m_scene;
        private UUID m_owner;
        private IDialogModule m_dialog;
        private readonly List<string> m_alerts = new List<string>();

        [SetUp]
        public void Setup()
        {
            m_scene = SceneHelper.CreateFullScene(19263, 1000, 1000);
            m_owner = UUID.Random();
            m_alerts.Clear();
            m_dialog = Substitute.For<IDialogModule>();
            m_dialog.When(d => d.SendAlertToUser(Arg.Any<UUID>(), Arg.Any<string>())).Do(call =>
            {
                lock (m_alerts) m_alerts.Add(call.ArgAt<string>(1));
            });
            m_scene.RegisterModuleInterface<IDialogModule>(m_dialog);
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

        private SceneObjectGroup Box(int index, bool physical)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(100f + index % 7 * 0.5f, 100f + index / 7 % 7 * 0.5f, 60f + index / 49 * 0.5f), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "box" + index;
            root.OwnerID = m_owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            if (physical) group.UpdateFlags(true, false, false, false, null);
            return group;
        }

        private void PhysicsDone()
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)m_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene => done.Set()));
                Assert.That(done.Wait(30000), Is.True);
            }
        }

        private void WaitForChildren(JoltPrim root, int children)
        {
            for (int i = 0; i < 6000 && root.ChildShapes.Count < children; i++)
                Thread.Sleep(5);
            Assert.That(root.ChildShapes.Count, Is.EqualTo(children));
            PhysicsDone();
        }

        private (SceneObjectGroup root, JoltPrim physics) LinkedPhysical(int boxes)
        {
            SceneObjectGroup root = Box(0, true);
            List<SceneObjectGroup> children = Enumerable.Range(1, boxes - 1).Select(i => Box(i, true)).ToList();
            PhysicsDone();
            JoltPrim physics = root.RootPart.PhysActor;
            Assert.That(physics.IsPhysical, Is.True, "the setup: a physical root");
            lock (m_alerts) m_alerts.Clear();

            MockClientAPI viewer = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            m_scene.SceneGraph.LinkObjects(viewer, root.RootPart.LocalId, children.Select(c => c.RootPart.LocalId).ToList());
            WaitForChildren(physics, boxes - 1);
            return (root, physics);
        }

        [Test]
        public void ALinkOf300PhysicalBoxesGivesTheOwnerOneAlertWithTheCount()
        {
            var set = LinkedPhysical(300);

            string[] alerts;
            lock (m_alerts) alerts = m_alerts.ToArray();
            Assert.That(alerts, Has.Length.EqualTo(1), "one alert for the link, not one for each of the 44 children left out");
            Assert.That(alerts[0], Does.Contain("44"));
            Assert.That(alerts[0], Does.Contain("256"));
            Assert.That(alerts[0].Split(new[] { "too complex" }, System.StringSplitOptions.None), Has.Length.EqualTo(2), "the words that open the alert are said once: " + alerts[0]);
        }

        [Test]
        public void TheObjectStaysPhysicalAndItsFlagSaysSo()
        {
            var set = LinkedPhysical(300);

            Assert.That(set.physics.IsPhysical, Is.True, "the engine's body is physical");
            Assert.That(set.root.RootPart.GetEffectiveObjectFlags() & PrimFlags.Physics, Is.EqualTo(PrimFlags.Physics), "and so is the flag the viewer and llGetStatus read");
            Assert.That(set.root.GetParts().All(p => (p.GetEffectiveObjectFlags() & PrimFlags.Physics) == PrimFlags.Physics), Is.True, "on every prim of the object");
            Assert.That(set.physics.TotalComplexity, Is.EqualTo(256));
            Assert.That(set.root.PartCount, Is.EqualTo(300), "the children left out are still linked");
        }

        [Test]
        public void ALinkThatFitsGivesNoAlert()
        {
            var set = LinkedPhysical(50);

            lock (m_alerts) Assert.That(m_alerts, Is.Empty);
            Assert.That((set.root.RootPart.GetEffectiveObjectFlags() & PrimFlags.Physics), Is.EqualTo(PrimFlags.Physics));
        }

        [Test]
        public void MakingTooManyBoxesPhysicalIsRefusedWholeAndTheFlagIsClearedAsBefore()
        {
            SceneObjectGroup root = Box(0, false);
            List<SceneObjectGroup> children = Enumerable.Range(1, 257).Select(i => Box(i, false)).ToList();
            PhysicsDone();
            MockClientAPI viewer = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            m_scene.SceneGraph.LinkObjects(viewer, root.RootPart.LocalId, children.Select(c => c.RootPart.LocalId).ToList());
            JoltPrim physics = root.RootPart.PhysActor;
            WaitForChildren(physics, 257);
            lock (m_alerts) m_alerts.Clear();

            root.UpdateFlags(true, false, false, false, null);
            // the remeshing of the whole set comes back to the engine's thread some time after the request
            for (int i = 0; i < 2000; i++)
            {
                lock (m_alerts) if (m_alerts.Count > 0) break;
                Thread.Sleep(5);
            }
            PhysicsDone();

            string[] alerts;
            lock (m_alerts) alerts = m_alerts.ToArray();
            Assert.That(alerts, Is.EqualTo(new[] { "Object was too complex to be made physical: (258 of 256 convex hulls)" }), "one alert, with its words once");
            Assert.That(physics.IsPhysical, Is.False, "the engine refused");
            Assert.That(root.RootPart.GetEffectiveObjectFlags() & PrimFlags.Physics, Is.EqualTo((PrimFlags)0), "and the flag says so");
        }
    }
}
