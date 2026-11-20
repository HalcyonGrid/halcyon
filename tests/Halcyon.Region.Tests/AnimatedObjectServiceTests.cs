using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Animated mesh on the region's side (handoff brief 15 session 2, items 3 and 4): who may mark an object animated and what the region checks first, the animations that run on its
    /// prims, the limits on them, and what viewers are sent (and not sent) when they change.
    /// </summary>
    [TestFixture]
    public class AnimatedObjectServiceTests
    {
        private Scene m_scene;
        private UUID m_owner;
        private int m_nextLocalId = 5000;

        [SetUp]
        public void Setup()
        {
            Make(null);
        }

        private void Make(System.Action<Halcyon.Configuration.IConfigSource> configure)
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = SceneHelper.CreateFullScene(19260, 1000, 1000, null, null, configure);
            new SceneViewModule().AddRegion(m_scene);
            m_owner = UUID.Random();
            // The scene refuses an edit to anyone but the owner, as the permissions module does.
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

        /// <summary>A linkset whose root is a mesh with <paramref name="vertices"/> vertices (an object an owner may mark animated); 0 vertices is a plain box.</summary>
        private SceneObjectGroup Rez(int vertices = 300, int children = 0)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            if (vertices > 0)
            {
                shape.SculptEntry = true;
                shape.SculptType = (byte)SculptType.Mesh;
                shape.VertexCount = vertices;
            }
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Pet";
            root.OwnerID = m_owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
            {
                SceneObjectPart child = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false);
                child.Name = "Part" + i;
                child.OwnerID = m_owner;
                group.AddPart(child);
            }
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static readonly byte[] On = { 1, 0, 0, 0 };
        private static readonly byte[] Off = { 0, 0, 0, 0 };

        private void Ask(UUID agent, SceneObjectPart part, bool inUse, byte[] data)
        {
            m_scene.SceneContents.UpdateExtraParam(agent, part.LocalId, PrimitiveBaseShape.ExtendedMeshParamType, inUse, data);
        }

        // A presence with the scene view the region gives a logged-in agent (the test constructor makes none, and the full one needs a whole logged-in agent).
        private ScenePresence Present(MockClientAPI client)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(presence, new SceneView(presence, false));
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private MockClientAPI Observer(params SceneObjectPart[] seen)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence presence = Present(client);
            Assert.That(presence.SceneView, Is.Not.Null, "the scene view module is registered");
            foreach (SceneObjectPart part in seen)
            {
                try { presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate); }
                catch (System.Exception e) { Assert.Fail(e.ToString()); }
            }
            client.ObjectAnimationsSent.Clear();
            return client;
        }

        private static UUID Anim(int n)
        {
            return new UUID("00000000-0000-0000-0000-" + n.ToString("D12"));
        }

        // ---- who may mark an object animated ----

        [Test]
        public void TheOwnerMarksTheRootAnimatedAndUnmarksItAndTheObjectIsSavedAndSentAgain()
        {
            SceneObjectGroup group = Rez();
            int full = group.RootPart.FullUpdateCounter;
            byte[] meshOnly = group.RootPart.Shape.ExtraParams;   // the mesh's own sculpt parameter

            Ask(m_owner, group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.True);
            Assert.That(group.RootPart.FullUpdateCounter, Is.GreaterThan(full), "a full update with the new extra parameters is scheduled");
            byte[] marked = group.RootPart.Shape.ExtraParams;
            Assert.That(marked[0], Is.EqualTo(meshOnly[0] + 1), "one more parameter");
            Assert.That(marked.Skip(marked.Length - 10).ToArray(), Is.EqualTo(new byte[] { 0x70, 0, 4, 0, 0, 0, 1, 0, 0, 0 }), "ours, after the ones that were always there");

            // The viewer's checkbox off is the parameter in use with no flags.
            Ask(m_owner, group.RootPart, true, Off);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(group.RootPart.Shape.ExtraParams, Is.EqualTo(meshOnly));
        }

        [Test]
        public void SomeoneWhoMayNotEditTheObjectCannotMarkItAnimated()
        {
            SceneObjectGroup group = Rez();
            Ask(UUID.Random(), group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void SomeoneWhoMayNotEditTheObjectCannotTakeTheMarkOff()
        {
            SceneObjectGroup group = Rez();
            Ask(m_owner, group.RootPart, true, On);
            Ask(UUID.Random(), group.RootPart, false, new byte[0]);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void ThePrimsOfAnotherLinksetAreNotReachedThroughThisOnesLocalId()
        {
            SceneObjectGroup mine = Rez();
            SceneObjectGroup theirs = Rez();
            theirs.RootPart.OwnerID = UUID.Random();
            theirs.OwnerID = theirs.RootPart.OwnerID;

            Ask(m_owner, theirs.RootPart, true, On);
            Assert.That(theirs.RootPart.Shape.AnimatedMeshEnabled, Is.False, "another agent's object");
            Assert.That(mine.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void AChildPrimIsNotMarkedAnimated()
        {
            SceneObjectGroup group = Rez(300, 1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            Ask(m_owner, child, true, On);
            Assert.That(child.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(3)]
        [TestCase(5)]
        [TestCase(1000)]
        public void AParameterThatIsNotFourBytesMarksNothing(int length)
        {
            SceneObjectGroup group = Rez();
            Ask(m_owner, group.RootPart, true, Enumerable.Repeat((byte)0xFF, length).ToArray());
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void ANullParameterMarksNothingAndDoesNotThrow()
        {
            SceneObjectGroup group = Rez();
            Assert.DoesNotThrow(() => Ask(m_owner, group.RootPart, true, null));
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void AnObjectThatIsCertainlyOverTheTriangleBudgetIsRefusedAndTheViewerIsSentTheObjectAsItIs()
        {
            // 100000 triangles is the budget; a mesh of 300003 vertices has at least 100001.
            SceneObjectGroup over = Rez(300003);
            SceneObjectGroup under = Rez(300000);
            MockClientAPI requester = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            Present(requester);

            Ask(m_owner, over.RootPart, true, On);
            Assert.That(over.RootPart.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(requester.PrimitivesSent, Is.EqualTo(new object[] { over.RootPart }), "the requesting viewer is sent the object again, which puts its checkbox back");

            Ask(m_owner, under.RootPart, true, On);
            Assert.That(under.RootPart.Shape.AnimatedMeshEnabled, Is.True);
        }

        // ---- a refused mark costs one update to the requester, and nothing to anyone else (review finding 8) ----

        [Test]
        public void ARepeatedRefusedMarkSendsNothingToTheOtherViewers()
        {
            SceneObjectGroup over = Rez(300003);
            MockClientAPI requester = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            ScenePresence requesterPresence = Present(requester);
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence otherPresence = Present(other);
            requesterPresence.SceneView.SendPartUpdate(over.RootPart, PrimUpdateFlags.FullUpdate);
            otherPresence.SceneView.SendPartUpdate(over.RootPart, PrimUpdateFlags.FullUpdate);
            requester.PrimitivesSent.Clear();
            other.PrimitivesSent.Clear();

            for (int i = 0; i < 20; i++)
                Ask(m_owner, over.RootPart, true, On);
            // The scene's update queue, as the frame loop would run it.
            requesterPresence.SceneView.SendPrimUpdates();
            otherPresence.SceneView.SendPrimUpdates();

            Assert.That(over.RootPart.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(requester.PrimitivesSent, Has.Count.EqualTo(20), "the one who asked is told each time");
            Assert.That(other.PrimitivesSent, Is.Empty, "nobody else is");
        }

        [Test]
        public void APlainPrimCannotBeMarkedAnimated()
        {
            SceneObjectGroup plain = Rez(0);
            MockClientAPI requester = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            Present(requester);
            Ask(m_owner, plain.RootPart, true, On);
            Assert.That(plain.RootPart.Shape.AnimatedMeshEnabled, Is.False, "a prim that is not a mesh is not an animated object: it would get round the triangle budget");
            Assert.That(requester.PrimitivesSent, Is.Not.Empty, "the checkbox is put back");
        }

        [Test]
        public void AMeshWhoseVertexCountIsNotKnownCannotBeMarkedAnimated()
        {
            SceneObjectGroup group = Rez(1);
            group.RootPart.Shape.VertexCount = 0;
            Ask(m_owner, group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void ASculptThatIsNotAMeshCannotBeMarkedAnimated()
        {
            SceneObjectGroup group = Rez(300);
            group.RootPart.Shape.SculptType = (byte)SculptType.Sphere;
            Ask(m_owner, group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void AnAnimatedRootThatStopsBeingAMeshIsNotAnimatedAnyMoreAndItsAnimationsStop()
        {
            SceneObjectGroup group = Animated();
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            MockClientAPI viewer = Observer(group.RootPart);

            // The viewer's build tool turning the mesh into a sphere: the sculpt parameter in use with another type.
            byte[] sculpt = new byte[17];
            group.RootPart.Shape.SculptTexture.GetBytes().CopyTo(sculpt, 0);
            sculpt[16] = (byte)SculptType.Sphere;
            m_scene.SceneContents.UpdateExtraParam(m_owner, group.RootPart.LocalId, 0x30, true, sculpt);
            m_scene.ObjectAnimations.Flush();

            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(group.RootPart.GetObjectAnimations(), Is.Empty);
            Assert.That(viewer.ObjectAnimationsSent.Last().Animations, Is.Empty);
        }

        [Test]
        public void TheBudgetIsTheOneTheOperatorSets()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxTriangles", "1000"); });
            SceneObjectGroup group = Rez(3003);
            Ask(m_owner, group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void ARegionThatDoesNoAnimatedMeshRefusesTheMark()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("Enabled", "false"); });
            SceneObjectGroup group = Rez();
            Ask(m_owner, group.RootPart, true, On);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void AnAvatarCannotWearMoreAnimatedObjectsThanTheRegionAllows()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxAgentAttachments", "1"); });
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            ScenePresence wearer = Present(client);

            SceneObjectGroup first = Rez();
            SceneObjectGroup second = Rez();
            foreach (SceneObjectGroup worn in new[] { first, second })
            {
                worn.RootPart.Shape.State = 1;
                wearer.AddAttachment(worn);
            }

            Ask(m_owner, first.RootPart, true, On);
            Ask(m_owner, second.RootPart, true, On);

            Assert.That(first.RootPart.Shape.AnimatedMeshEnabled, Is.True);
            Assert.That(second.RootPart.Shape.AnimatedMeshEnabled, Is.False, "the second would be one more than 1");
        }

        // ---- animations ----

        private SceneObjectGroup Animated(int children = 0)
        {
            SceneObjectGroup group = Rez(300, children);
            Ask(m_owner, group.RootPart, true, On);
            return group;
        }

        [Test]
        public void AnAnimationStartsOnceAndStopsOnce()
        {
            SceneObjectGroup group = Animated();
            ObjectAnimationService service = m_scene.ObjectAnimations;

            Assert.That(service.Start(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(service.Start(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.AlreadyRunning));
            Assert.That(service.Start(group.RootPart, Anim(2)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(group.RootPart.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Anim(1), Anim(2) }));

            Assert.That(service.Stop(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Stopped));
            Assert.That(service.Stop(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.NotRunning));
            Assert.That(group.RootPart.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Anim(2) }));
        }

        [Test]
        public void StartingOneAgainIsNotARestartSoItsSequenceDoesNotChange()
        {
            SceneObjectGroup group = Animated();
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            int sequence = group.RootPart.GetObjectAnimations()[0].Sequence;
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            Assert.That(group.RootPart.GetObjectAnimations()[0].Sequence, Is.EqualTo(sequence));
        }

        [Test]
        public void ObjectsThatAreNotAnimatedRunNoAnimationAndSayNothing()
        {
            SceneObjectGroup group = Rez();
            Assert.That(m_scene.ObjectAnimations.Start(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.NotAnimated));
            Assert.That(m_scene.ObjectAnimations.Stop(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.NotAnimated));
            Assert.That(group.RootPart.GetObjectAnimations(), Is.Empty);
        }

        [Test]
        public void EachPrimKeepsItsOwnList()
        {
            SceneObjectGroup group = Animated(1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);

            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.Start(child, Anim(2));

            Assert.That(group.RootPart.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Anim(1) }));
            Assert.That(child.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Anim(2) }));
        }

        [Test]
        public void UnmarkingTheObjectStopsEveryAnimationAndTellsTheViewers()
        {
            SceneObjectGroup group = Animated(1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.Start(child, Anim(2));
            MockClientAPI viewer = Observer(group.RootPart, child);
            m_scene.ObjectAnimations.Flush();
            viewer.ObjectAnimationsSent.Clear();

            Ask(m_owner, group.RootPart, true, Off);
            m_scene.ObjectAnimations.Flush();

            Assert.That(group.RootPart.GetObjectAnimations(), Is.Empty);
            Assert.That(child.GetObjectAnimations(), Is.Empty);
            Assert.That(viewer.ObjectAnimationsSent.Select(s => s.ObjectId), Is.EquivalentTo(new[] { group.RootPart.UUID, child.UUID }));
            Assert.That(viewer.ObjectAnimationsSent.All(s => s.Animations.Length == 0), Is.True, "an empty list says none run");
            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0));
        }

        [Test]
        public void ACopyStartsWithNoAnimationsRunning()
        {
            SceneObjectGroup group = Animated();
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            SceneObjectPart copy = group.RootPart.Copy(9999, m_owner, UUID.Zero, 1, true, false);
            Assert.That(copy.HasObjectAnimations(), Is.False);
            Assert.That(group.RootPart.HasObjectAnimations(), Is.True);
        }

        // ---- limits ----

        [Test]
        public void AnAnimationBeyondThePrimsLimitIsRefused()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxAnimationsPerPrim", "2"); });
            SceneObjectGroup group = Animated();
            Assert.That(m_scene.ObjectAnimations.Start(group.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(group.RootPart, Anim(2)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(group.RootPart, Anim(3)), Is.EqualTo(ObjectAnimationResult.TooManyOnPrim));
            Assert.That(group.RootPart.GetObjectAnimations(), Has.Length.EqualTo(2));
        }

        [Test]
        public void TheRegionLimitsHowManyAnimatedObjectsRunAtOnce()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxRunningObjects", "2"); });
            SceneObjectGroup a = Animated();
            SceneObjectGroup b = Animated();
            SceneObjectGroup c = Animated();

            Assert.That(m_scene.ObjectAnimations.Start(a.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(b.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(c.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.TooManyObjects));
            Assert.That(m_scene.ObjectAnimations.Start(a.RootPart, Anim(2)), Is.EqualTo(ObjectAnimationResult.Started), "one that already runs may start more");

            // A stopped one gives its place back.
            m_scene.ObjectAnimations.Stop(b.RootPart, Anim(1));
            Assert.That(m_scene.ObjectAnimations.Start(c.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
        }

        [Test]
        public void TheLinkedPrimsOfOneObjectAreOneObjectToTheRegionLimit()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxRunningObjects", "1"); });
            SceneObjectGroup group = Animated(2);
            foreach (SceneObjectPart part in group.GetParts())
                Assert.That(m_scene.ObjectAnimations.Start(part, Anim(1)), Is.Not.EqualTo(ObjectAnimationResult.TooManyObjects));
            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(1));
        }

        [Test]
        public void AnAvatarsWornAnimatedObjectsThatRunAreLimited()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxAgentAttachments", "1"); });
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            ScenePresence wearer = Present(client);

            SceneObjectGroup first = Animated();
            SceneObjectGroup second = Animated();
            foreach (SceneObjectGroup worn in new[] { first, second })
            {
                worn.RootPart.Shape.State = 1;
                wearer.AddAttachment(worn);
            }

            Assert.That(m_scene.ObjectAnimations.Start(first.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(second.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.TooManyAttachments));
        }

        // ---- what viewers are sent ----

        [Test]
        public void AViewerThatHasTheObjectIsToldOfAChangeAndOneThatDoesNotIsNot()
        {
            SceneObjectGroup group = Animated();
            MockClientAPI sees = Observer(group.RootPart);
            MockClientAPI doesNot = Observer();

            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.Flush();

            Assert.That(sees.ObjectAnimationsSent, Has.Count.EqualTo(1));
            Assert.That(sees.ObjectAnimationsSent[0].ObjectId, Is.EqualTo(group.RootPart.UUID));
            Assert.That(sees.ObjectAnimationsSent[0].Animations, Is.EqualTo(new[] { Anim(1) }));
            Assert.That(sees.ObjectAnimationsSent[0].Sequences[0], Is.EqualTo(1));
            Assert.That(doesNot.ObjectAnimationsSent, Is.Empty);

            // A flush with nothing changed sends nothing.
            m_scene.ObjectAnimations.Flush();
            Assert.That(sees.ObjectAnimationsSent, Has.Count.EqualTo(1));
        }

        [Test]
        public void ChangesInsideTheIntervalAreOneMessageWithTheStateAtTheEnd()
        {
            SceneObjectGroup group = Animated();
            MockClientAPI viewer = Observer(group.RootPart);

            // A script that starts and stops animations in a loop.
            for (int i = 0; i < 2000; i++)
            {
                m_scene.ObjectAnimations.Start(group.RootPart, Anim(1 + i % 3));
                m_scene.ObjectAnimations.Stop(group.RootPart, Anim(1 + (i + 1) % 3));
            }
            m_scene.ObjectAnimations.Flush();

            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(1), "one message however many changes");
            Assert.That(viewer.ObjectAnimationsSent[0].Animations, Is.EquivalentTo(group.RootPart.GetObjectAnimations().Select(r => r.AnimationId)));
        }

        [Test]
        public void ManyAnimatedObjectsChangingAtOnceCostEachViewerOneMessageForEach()
        {
            SceneObjectGroup[] groups = Enumerable.Range(0, 20).Select(_ => Animated()).ToArray();
            MockClientAPI viewer = Observer(groups.Select(g => g.RootPart).ToArray());

            for (int round = 0; round < 50; round++)
                foreach (SceneObjectGroup g in groups)
                {
                    m_scene.ObjectAnimations.Start(g.RootPart, Anim(1));
                    m_scene.ObjectAnimations.Stop(g.RootPart, Anim(1));
                }
            m_scene.ObjectAnimations.Flush();

            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(20));
        }

        [Test]
        public void TheFrameLoopSendsOnlyOncePerInterval()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("UpdateIntervalMs", "10000"); });
            SceneObjectGroup group = Animated();
            MockClientAPI viewer = Observer(group.RootPart);

            m_scene.ObjectAnimations.OnFrame();             // the first frame is after an interval since the start of time: it sends nothing, there is nothing
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.OnFrame();             // inside the interval since that flush
            Assert.That(viewer.ObjectAnimationsSent, Is.Empty, "inside the interval nothing is sent");

            m_scene.ObjectAnimations.Flush();
            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(1));
        }

        [Test]
        public void AViewerSentTheObjectForTheFirstTimeIsToldWhatRuns()
        {
            SceneObjectGroup group = Animated();
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(2));
            m_scene.ObjectAnimations.Flush();

            MockClientAPI arriving = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence presence = Present(arriving);
            presence.SceneView.SendPartUpdate(group.RootPart, PrimUpdateFlags.FullUpdate);

            Assert.That(arriving.ObjectAnimationsSent, Has.Count.EqualTo(1));
            Assert.That(arriving.ObjectAnimationsSent[0].Animations, Is.EqualTo(new[] { Anim(1), Anim(2) }));
        }

        [Test]
        public void AnObjectWithNothingRunningSendsAnArrivingViewerNoMessage()
        {
            SceneObjectGroup group = Animated();
            MockClientAPI arriving = Observer(group.RootPart);
            Assert.That(arriving.ObjectAnimationsSent, Is.Empty);
        }

        [Test]
        public void ADeletedObjectIsNotSentAndGivesItsPlaceBack()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxRunningObjects", "1"); });
            SceneObjectGroup gone = Animated();
            MockClientAPI viewer = Observer(gone.RootPart);
            m_scene.ObjectAnimations.Start(gone.RootPart, Anim(1));

            gone.DeleteGroup(true);
            m_scene.ObjectAnimations.Flush();
            Assert.That(viewer.ObjectAnimationsSent, Is.Empty);

            SceneObjectGroup next = Animated();
            Assert.That(m_scene.ObjectAnimations.Start(next.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
        }

        [Test]
        public void ADeletedObjectGivesItsPlaceBackAtOnceWithoutWaitingForASend()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxRunningObjects", "1"); });
            SceneObjectGroup gone = Animated();
            m_scene.ObjectAnimations.Start(gone.RootPart, Anim(1));
            gone.DeleteGroup(true);

            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0));
            SceneObjectGroup next = Animated();
            Assert.That(m_scene.ObjectAnimations.Start(next.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
        }

        // ---- link and unlink (review finding 1): what is not part of an animated object any more is not counted and is not left running ----

        [Test]
        public void AChildUnlinkedFromAnAnimatedLinksetNoLongerCountsAgainstTheLimit()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxRunningObjects", "3"); });
            for (int i = 0; i < 100; i++)
            {
                SceneObjectGroup group = Animated(1);
                SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
                Assert.That(m_scene.ObjectAnimations.Start(child, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started), "round " + i);
                group.DelinkFromGroup(child, true, true);
                Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0), "round " + i);
            }

            SceneObjectGroup next = Animated();
            Assert.That(m_scene.ObjectAnimations.Start(next.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started), "a hundred unlinks did not fill the region's limit");
        }

        [Test]
        public void TheViewersAreToldAnEmptyListForAChildThatIsUnlinked()
        {
            SceneObjectGroup group = Animated(1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            m_scene.ObjectAnimations.Start(child, Anim(1));
            MockClientAPI viewer = Observer(group.RootPart, child);
            m_scene.ObjectAnimations.Flush();
            viewer.ObjectAnimationsSent.Clear();

            group.DelinkFromGroup(child, true, true);
            m_scene.ObjectAnimations.Flush();

            Assert.That(child.GetObjectAnimations(), Is.Empty, "the unlinked prim is a plain object now");
            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId).ToArray(), Is.EqualTo(new[] { child.UUID }));
            Assert.That(viewer.ObjectAnimationsSent[0].Animations, Is.Empty);
        }

        [Test]
        public void LinkingAnAnimatedObjectUnderARootThatIsNotAnimatedStopsItsAnimationsAndTellsTheViewers()
        {
            SceneObjectGroup plainRoot = Rez();
            SceneObjectGroup animated = Animated();
            m_scene.ObjectAnimations.Start(animated.RootPart, Anim(1));
            MockClientAPI viewer = Observer(animated.RootPart);
            m_scene.ObjectAnimations.Flush();
            viewer.ObjectAnimationsSent.Clear();

            plainRoot.LinkOtherGroupPrimsToThisGroup(animated);
            m_scene.ObjectAnimations.Flush();

            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0));
            Assert.That(animated.RootPart.GetObjectAnimations(), Is.Empty);
            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId), Is.EqualTo(new[] { animated.RootPart.UUID }));
            Assert.That(viewer.ObjectAnimationsSent[0].Animations, Is.Empty);
            Assert.That(animated.RootPart.Shape.AnimatedMeshEnabled, Is.False, "a child carries no mark, as one read from storage does not");
        }

        [Test]
        public void LinkingTwoAnimatedObjectsMakesOneObjectToTheLimit()
        {
            SceneObjectGroup first = Animated();
            SceneObjectGroup second = Animated();
            m_scene.ObjectAnimations.Start(first.RootPart, Anim(1));
            m_scene.ObjectAnimations.Start(second.RootPart, Anim(2));
            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(2));

            first.LinkOtherGroupPrimsToThisGroup(second);

            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(1));
            Assert.That(second.RootPart.GetObjectAnimations().Select(r => r.AnimationId), Is.EqualTo(new[] { Anim(2) }), "it is part of an animated object, so it still runs");
        }

        [Test]
        public void TheCountOfRunningObjectsFollowsWhateverHappensToThem()
        {
            // The count is kept per group, not found by looking: after a random mix of starts, stops, links, unlinks, unmarks and deletes it is what a count by looking finds.
            System.Random random = new System.Random(20261120);
            List<SceneObjectGroup> groups = new List<SceneObjectGroup>();
            for (int i = 0; i < 8; i++)
                groups.Add(Animated(2));

            for (int step = 0; step < 400; step++)
            {
                SceneObjectGroup group = groups[random.Next(groups.Count)];
                if (group.IsDeleted)
                    continue;
                SceneObjectPart[] parts = group.GetParts().ToArray();
                SceneObjectPart part = parts[random.Next(parts.Length)];
                switch (random.Next(7))
                {
                    case 0: case 1: m_scene.ObjectAnimations.Start(part, Anim(1 + random.Next(2))); break;
                    case 2: m_scene.ObjectAnimations.Stop(part, Anim(1 + random.Next(2))); break;
                    case 3:
                        if (parts.Length > 1 && part != group.RootPart)
                            group.DelinkFromGroup(part, true, true);
                        break;
                    case 4:
                        SceneObjectGroup other = groups[random.Next(groups.Count)];
                        if (other != group && !other.IsDeleted)
                            group.LinkOtherGroupPrimsToThisGroup(other);
                        break;
                    case 5:
                        Ask(m_owner, group.RootPart, true, random.Next(2) == 0 ? On : Off);
                        break;
                    case 6:
                        if (random.Next(6) == 0)
                            group.DeleteGroup(true);
                        break;
                }

                // Groups made by an unlink are part of the world too.
                foreach (SceneObjectGroup made in m_scene.SceneContents.GetEntities().OfType<SceneObjectGroup>())
                    if (!groups.Contains(made))
                        groups.Add(made);

                int byLooking = groups.Where(g => !g.IsDeleted && g.GetParts().Any(p => p.GetObjectAnimations().Length > 0)).Distinct().Count();
                Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(byLooking), "after step " + step);
            }
        }

        [Test]
        public void StartingWhileTheObjectIsBeingUnmarkedLeavesNothingRunningOnAnObjectThatIsNotAnimated()
        {
            // Start checks that the object is animated and then takes the lock; an unmark and its ClearGroup between the two must not leave a list behind.
            for (int round = 0; round < 300; round++)
            {
                SceneObjectGroup group = Animated();
                System.Threading.Barrier barrier = new System.Threading.Barrier(2);
                System.Threading.Tasks.Task starter = System.Threading.Tasks.Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
                });
                System.Threading.Tasks.Task unmarker = System.Threading.Tasks.Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    group.RootPart.Shape.ExtendedMeshFlags = 0;
                    m_scene.ObjectAnimations.ClearGroup(group, true);
                });
                System.Threading.Tasks.Task.WaitAll(starter, unmarker);

                Assert.That(group.RootPart.ObjectAnimationsOrNull == null || group.RootPart.ObjectAnimationsOrNull.Count == 0, Is.True, "round " + round + ": a list was left on an object that is not animated");
                Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0), "round " + round);
            }
        }

        // ---- attachments (review finding 6) ----

        [Test]
        public void AnAttachmentWhoseWearerIsNotInTheRegionDoesNotStart()
        {
            SceneObjectGroup worn = Animated();
            worn.RootPart.Shape.State = 1;   // an attachment point, with nobody wearing it here
            Assert.That(m_scene.ObjectAnimations.Start(worn.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.WearerNotPresent));
            Assert.That(worn.RootPart.GetObjectAnimations(), Is.Empty);
            Assert.That(m_scene.ObjectAnimations.RunningObjectCount, Is.EqualTo(0));
        }

        [Test]
        public void AnAnimatedObjectAttachedBeyondTheWearersLimitIsRefusedItsStartNotItsAttach()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxAgentAttachments", "1"); });
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            ScenePresence wearer = Present(client);

            SceneObjectGroup first = Animated();
            SceneObjectGroup second = Animated();
            foreach (SceneObjectGroup worn in new[] { first, second })
            {
                worn.RootPart.Shape.State = 1;
                wearer.AddAttachment(worn);
            }
            Assert.That(wearer.GetAttachments(), Is.EquivalentTo(new[] { first, second }), "both are worn: the attach was not refused");

            // Neither runs yet: the second is over the limit all the same, because it is the one attached after the limit was reached.
            Assert.That(m_scene.ObjectAnimations.Start(second.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.TooManyAttachments));
            Assert.That(m_scene.ObjectAnimations.Start(first.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            Assert.That(m_scene.ObjectAnimations.Start(second.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.TooManyAttachments));

            // The wearer takes the first off: the second is within the limit now.
            wearer.RemoveAttachment(first);
            Assert.That(m_scene.ObjectAnimations.Start(second.RootPart, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
        }

        // ---- the animation a name means (review finding 7) ----

        private static TaskInventoryItem Item(SceneObjectPart part, string name, AssetType type, UUID asset)
        {
            TaskInventoryItem item = new TaskInventoryItem { ItemID = UUID.Random(), AssetID = asset, Name = name, Type = (int)type, ParentID = part.UUID, ParentPartID = part.UUID, OwnerID = part.OwnerID };
            lock (part.TaskInventory)
                part.TaskInventory.Add(item.ItemID, item);
            return item;
        }

        [Test]
        public void ANameThatAnItemOfAnotherTypeHasFirstStillFindsTheAnimationAfterIt()
        {
            SceneObjectGroup group = Animated();
            UUID notecardAsset = UUID.Random();
            UUID animationAsset = UUID.Random();
            Item(group.RootPart, "walk", AssetType.Notecard, notecardAsset);
            Item(group.RootPart, "walk", AssetType.Animation, animationAsset);

            Assert.That(m_scene.ObjectAnimations.ResolveToStart(group.RootPart, "walk"), Is.EqualTo(animationAsset));
        }

        [Test]
        public void ANameOnlyANonAnimationItemHasFallsThroughToTheBuiltInAnimation()
        {
            SceneObjectGroup group = Animated();
            Item(group.RootPart, "walk", AssetType.Notecard, UUID.Random());

            // (The built-in list is read from data/avataranimations.xml in the working directory, which a test run does not have: the one name is put there for this test.)
            UUID builtIn = new UUID("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");
            bool added = AnimationSet.Animations.AnimsUUID.TryAdd("WALK", builtIn);
            try
            {
                Assert.That(m_scene.ObjectAnimations.ResolveToStart(group.RootPart, "walk"), Is.EqualTo(builtIn), "the built-in WALK");
                Assert.That(m_scene.ObjectAnimations.ResolveToStart(group.RootPart, "no such animation"), Is.EqualTo(UUID.Zero));
            }
            finally
            {
                if (added)
                    AnimationSet.Animations.AnimsUUID.Remove("WALK");
            }
        }

        // ---- the per-viewer budget (review finding 2) ----

        private SceneObjectGroup BigLinkset(int prims)
        {
            SceneObjectGroup group = Animated(prims - 1);
            foreach (SceneObjectPart part in group.GetParts())
                Assert.That(m_scene.ObjectAnimations.Start(part, Anim(1)), Is.EqualTo(ObjectAnimationResult.Started));
            return group;
        }

        [Test]
        public void TheBudgetIsThirtyTwoMessagesAViewerAnIntervalUnlessTheOperatorSaysOtherwise()
        {
            Assert.That(m_scene.ObjectAnimations.Settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(32));
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxMessagesPerViewerPerInterval", "5"); });
            Assert.That(m_scene.ObjectAnimations.Settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(5));
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxMessagesPerViewerPerInterval", "0"); });
            Assert.That(m_scene.ObjectAnimations.Settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(1), "never so low that nothing is ever sent");
        }

        [Test]
        public void ALinksetOf255PrimsWithAScriptInEachCostsAViewerNoMoreThanTheBudgetAnIntervalAndEveryPrimIsToldInTheEnd()
        {
            SceneObjectGroup group = BigLinkset(255);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            Assert.That(parts, Has.Length.EqualTo(255));
            MockClientAPI viewer = Observer(parts);

            int intervals = 0;
            while (viewer.ObjectAnimationsSent.Count < 255 && intervals < 20)
            {
                int before = viewer.ObjectAnimationsSent.Count;
                m_scene.ObjectAnimations.Flush();
                intervals++;
                Assert.That(viewer.ObjectAnimationsSent.Count - before, Is.LessThanOrEqualTo(32), "interval " + intervals);
            }

            Assert.That(intervals, Is.EqualTo(8), "255 at 32 an interval");
            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId), Is.EquivalentTo(parts.Select(p => p.UUID)), "each prim exactly once");
            Assert.That(viewer.ObjectAnimationsSent.All(m => m.Animations.SequenceEqual(new[] { Anim(1) })), Is.True);
            Assert.That(m_scene.ObjectAnimations.QueuedForViewers, Is.EqualTo(0));

            m_scene.ObjectAnimations.Flush();
            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(255), "and then nothing more");
        }

        [Test]
        public void EachViewerHasItsOwnBudget()
        {
            SceneObjectGroup group = BigLinkset(100);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            MockClientAPI one = Observer(parts);
            MockClientAPI two = Observer(parts);

            m_scene.ObjectAnimations.Flush();

            Assert.That(one.ObjectAnimationsSent, Has.Count.EqualTo(32));
            Assert.That(two.ObjectAnimationsSent, Has.Count.EqualTo(32));
        }

        [Test]
        public void ALaterChangeToAPrimThatIsStillWaitingIsWhatItIsToldAndItIsToldOnce()
        {
            SceneObjectGroup group = BigLinkset(100);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            MockClientAPI viewer = Observer(parts);
            m_scene.ObjectAnimations.Flush();
            HashSet<UUID> told = viewer.ObjectAnimationsSent.Select(m => m.ObjectId).ToHashSet();
            SceneObjectPart waiting = parts.First(p => !told.Contains(p.UUID));

            m_scene.ObjectAnimations.Stop(waiting, Anim(1));
            m_scene.ObjectAnimations.Start(waiting, Anim(2));
            while (viewer.ObjectAnimationsSent.Select(m => m.ObjectId).Distinct().Count() < 100)
                m_scene.ObjectAnimations.Flush();

            var about = viewer.ObjectAnimationsSent.Where(m => m.ObjectId == waiting.UUID).ToList();
            Assert.That(about, Has.Count.EqualTo(1));
            Assert.That(about[0].Animations, Is.EqualTo(new[] { Anim(2) }), "the state at its turn, not the one it was queued with");
        }

        [Test]
        public void AViewerEndsUpWithTheRightStateWhateverTheScriptsDidWhileItWaited()
        {
            SceneObjectGroup group = BigLinkset(200);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            MockClientAPI viewer = Observer(parts);
            System.Random random = new System.Random(7);

            for (int interval = 0; interval < 30; interval++)
            {
                for (int change = 0; change < 60; change++)
                {
                    SceneObjectPart part = parts[random.Next(parts.Length)];
                    if (random.Next(2) == 0)
                        m_scene.ObjectAnimations.Start(part, Anim(1 + random.Next(3)));
                    else
                        m_scene.ObjectAnimations.Stop(part, Anim(1 + random.Next(3)));
                }
                m_scene.ObjectAnimations.Flush();
                Assert.That(m_scene.ObjectAnimations.QueuedForViewers, Is.LessThanOrEqualTo(200), "nothing queues without bound");
            }
            for (int i = 0; i < 10; i++)
                m_scene.ObjectAnimations.Flush();

            // What the viewer last heard of each prim is the prim's state now (a prim it was never told of is one that was never changed from empty).
            foreach (SceneObjectPart part in parts)
            {
                var last = viewer.ObjectAnimationsSent.LastOrDefault(m => m.ObjectId == part.UUID);
                UUID[] now = part.GetObjectAnimations().Select(r => r.AnimationId).ToArray();
                Assert.That(last.Animations ?? new UUID[0], Is.EqualTo(now), part.Name);
            }
        }

        [Test]
        public void APrimThatChangesEveryIntervalDoesNotStarveTheOnesWaitingBehindIt()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("MaxMessagesPerViewerPerInterval", "4"); });
            SceneObjectGroup group = BigLinkset(40);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            MockClientAPI viewer = Observer(parts);

            for (int interval = 0; interval < 12; interval++)
            {
                m_scene.ObjectAnimations.Stop(parts[0], Anim(1));
                m_scene.ObjectAnimations.Start(parts[0], Anim(1));
                m_scene.ObjectAnimations.Flush();
            }

            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId).Distinct().Count(), Is.EqualTo(40), "all of them were told, in twelve intervals of four");
        }

        [Test]
        public void TheQueueOfAViewerThatLeavesIsDropped()
        {
            SceneObjectGroup group = BigLinkset(100);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            MockClientAPI viewer = Observer(parts);
            m_scene.ObjectAnimations.Flush();
            Assert.That(m_scene.ObjectAnimations.QueuedForViewers, Is.GreaterThan(0));

            m_scene.SceneContents.RemoveScenePresence(viewer.AgentId);
            m_scene.ObjectAnimations.Flush();

            Assert.That(m_scene.ObjectAnimations.QueuedForViewers, Is.EqualTo(0));
        }

        [Test]
        public void APrimThatIsDeletedWhileWaitingIsNotSentAndDoesNotLinger()
        {
            SceneObjectGroup keep = BigLinkset(40);
            SceneObjectGroup gone = Animated();
            m_scene.ObjectAnimations.Start(gone.RootPart, Anim(1));
            MockClientAPI viewer = Observer(keep.GetParts().Concat(new[] { gone.RootPart }).ToArray());

            gone.DeleteGroup(true);
            for (int i = 0; i < 5; i++)
                m_scene.ObjectAnimations.Flush();

            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId), Does.Not.Contain(gone.RootPart.UUID));
            Assert.That(viewer.ObjectAnimationsSent.Select(m => m.ObjectId).Distinct().Count(), Is.EqualTo(40));
            Assert.That(m_scene.ObjectAnimations.QueuedForViewers, Is.EqualTo(0));
        }

        // ---- the interval (review finding 9) ----

        [Test]
        public void TheFrameLoopSendsOnceTheIntervalHasPassedAndNotBefore()
        {
            Make(c => { c.AddConfig("AnimatedObjects").Set("UpdateIntervalMs", "200"); });
            SceneObjectGroup group = Animated();
            MockClientAPI viewer = Observer(group.RootPart);

            m_scene.ObjectAnimations.OnFrame();            // the first frame sends (the interval since the start of time has passed); nothing is waiting
            m_scene.ObjectAnimations.Start(group.RootPart, Anim(1));
            m_scene.ObjectAnimations.OnFrame();
            Assert.That(viewer.ObjectAnimationsSent, Is.Empty, "inside the interval nothing is sent");

            System.Threading.Thread.Sleep(260);
            m_scene.ObjectAnimations.OnFrame();
            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(1), "after it, the change is sent");

            m_scene.ObjectAnimations.Start(group.RootPart, Anim(2));
            m_scene.ObjectAnimations.OnFrame();
            Assert.That(viewer.ObjectAnimationsSent, Has.Count.EqualTo(1), "and the next one waits for the next interval");
        }
    }
}
