using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What observers are sent when a prim's PBR overrides change (handoff brief 17 stage e, ADR 0042 point 4): one <c>GenericStreamingMessage</c> of method 0x4175 for each marked prim an
    /// interval, a per-viewer budget, first in first out, each prim as it is when its turn comes, the viewer that is sent a prim for the first time told its set (outside the budget), and
    /// the four limits of the viewer that no message may cross. The model is <c>AnimatedObjectServiceTests</c>.
    /// </summary>
    [TestFixture]
    public class GltfOverrideMessageServiceTests
    {
        private const ushort Method = 0x4175;

        private Scene m_scene;
        private GltfMaterialService m_service;
        private readonly UUID m_owner = UUID.Random();
        private int m_nextLocalId = 7000;

        [SetUp]
        public void SetUp()
        {
            Make(null);
        }

        private void Make(Action<Halcyon.Configuration.IConfigSource> configure)
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = SceneHelper.CreateFullScene(17500, 1000, 1000, null, null, configure);
            new SceneViewModule().AddRegion(m_scene);
            m_service = m_scene.GltfMaterials;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Rez(int children = 0)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "root", OwnerID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
                group.AddPart(new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i, OwnerID = m_owner });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>A linkset of <paramref name="prims"/> prims, each with a material on face 0 and no override yet.</summary>
        private SceneObjectPart[] Linkset(int prims)
        {
            SceneObjectGroup group = Rez(prims - 1);
            SceneObjectPart[] parts = group.GetParts().ToArray();
            foreach (SceneObjectPart part in parts)
                Assert.That(m_scene.GltfMaterials.SetMaterial(part, 0, Asset(1), null), Is.EqualTo(GltfChange.Applied));
            return parts;
        }

        private SceneObjectPart WithMaterial()
        {
            SceneObjectPart part = Rez().RootPart;
            Assert.That(m_scene.GltfMaterials.SetMaterial(part, 0, Asset(1), null), Is.EqualTo(GltfChange.Applied));
            return part;
        }

        private static UUID Asset(int n)
        {
            return new UUID("00000000-0000-0000-0000-" + n.ToString("D12"));
        }

        private static GltfOverride Metal(float metallic)
        {
            return new GltfOverride { Metallic = metallic };
        }

        private ScenePresence Present(MockClientAPI client)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        /// <summary>A viewer that has been sent the prims; whatever the first send told it is forgotten, so that what is counted is what comes after.</summary>
        private MockClientAPI Observer(params SceneObjectPart[] seen)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence presence = Present(client);
            foreach (SceneObjectPart part in seen)
                presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate);
            client.GenericStreamingMessagesSent.Clear();
            return client;
        }

        /// <summary>A viewer that arrives now, and what the first send told it is kept.</summary>
        private MockClientAPI Arriving(params SceneObjectPart[] seen)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence presence = Present(client);
            foreach (SceneObjectPart part in seen)
                presence.SceneView.SendPartUpdate(part, PrimUpdateFlags.FullUpdate);
            return client;
        }

        // What a message says, read back from its text.
        private static string Text((ushort Method, byte[] Data) message)
        {
            return Encoding.ASCII.GetString(message.Data);
        }

        /// <summary>The prim's local id as the message writes it: an LLSD integer, which is signed (the region's local ids are 32-bit and may pass 2^31).</summary>
        private static int Id(SceneObjectPart part)
        {
            return unchecked((int)part.LocalId);
        }

        private static int IdOf(string text)
        {
            return int.Parse(Regex.Match(text, @"'id':i(-?\d+)").Groups[1].Value);
        }

        private static int[] FacesOf(string text)
        {
            string te = Regex.Match(text, @"'te':\[(.*?)\],'od'").Groups[1].Value;
            return te.Length == 0 ? new int[0] : te.Split(',').Select(f => int.Parse(f.TrimStart('i'))).ToArray();
        }

        private static List<string> TextsFor(MockClientAPI viewer, SceneObjectPart part)
        {
            lock (viewer.GenericStreamingMessagesSent)
                return viewer.GenericStreamingMessagesSent.Select(Text).Where(t => IdOf(t) == (int)part.LocalId).ToList();
        }

        private static List<int> Told(MockClientAPI viewer)
        {
            lock (viewer.GenericStreamingMessagesSent)
                return viewer.GenericStreamingMessagesSent.Select(m => IdOf(Text(m))).ToList();
        }

        /// <summary>The four limits of the observer, checked on what was really sent: the viewer reads past any of them.</summary>
        private static void AssertObeysTheObserversLimits(MockClientAPI viewer, int faceCount)
        {
            lock (viewer.GenericStreamingMessagesSent)
            {
                foreach ((ushort Method, byte[] Data) message in viewer.GenericStreamingMessagesSent)
                {
                    string text = Text(message);
                    Assert.That(message.Method, Is.EqualTo(Method));
                    Assert.That(message.Data.Length, Is.LessThanOrEqualTo(7168), "the viewer's buffer");
                    foreach (int face in FacesOf(text))
                    {
                        Assert.That(face, Is.LessThan(45), "the viewer's array of faces");
                        Assert.That(face, Is.LessThan(faceCount), "a face of the prim");
                    }
                    foreach (Match tex in Regex.Matches(text, @"'tex':\[([^\]]*)\]"))
                        Assert.That(tex.Groups[1].Value.Split(',').Length, Is.LessThanOrEqualTo(4), "the viewer's array of textures");
                    foreach (Match mode in Regex.Matches(text, @"'am':i(-?\d+)"))
                        Assert.That(int.Parse(mode.Groups[1].Value), Is.InRange(0, 2), "the alpha mode enum");
                }
            }
        }

        // ---- the message goes to viewers that have the prim

        [Test]
        public void AChangeIsSentToAViewerThatHasThePrimAsOneMessageOfMethod0x4175NamingThePrimAndTheFace()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI viewer = Observer(part);

            m_service.SetOverride(part, 0, new GltfOverride { BaseColor = new[] { 1f, 0.5f, 0.25f, 1f } });
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
            Assert.That(viewer.GenericStreamingMessagesSent[0].Method, Is.EqualTo(Method));
            Assert.That(Text(viewer.GenericStreamingMessagesSent[0]), Is.EqualTo("{'id':i" + Id(part) + ",'te':[i0],'od':[{'bc':[r1,r0.5,r0.25,r1]}]}"));
        }

        [Test]
        public void AViewerThatHasNotBeenSentThePrimIsSentNothing()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI stranger = Observer();
            MockClientAPI sees = Observer(part);

            m_service.SetOverride(part, 0, Metal(0.5f));
            m_service.Flush();

            Assert.That(stranger.GenericStreamingMessagesSent, Is.Empty, "a viewer is not told about objects it was never sent, and cannot probe for them");
            Assert.That(sees.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
            Assert.That(m_service.QueuedForViewers, Is.EqualTo(0));
        }

        [Test]
        public void ASecondFlushWithNothingChangedSendsNothing()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI viewer = Observer(part);
            m_service.SetOverride(part, 0, Metal(0.5f));
            m_service.Flush();

            m_service.Flush();
            m_service.SetOverride(part, 0, Metal(0.5f));   // the same again: nothing changed
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
            Assert.That(m_service.MessagesSent, Is.EqualTo(1));
        }

        [Test]
        public void ApplyingAMaterialThatChangesNoOverrideSendsNoOverrideMessage()
        {
            SceneObjectPart part = Rez().RootPart;
            MockClientAPI viewer = Observer(part);

            m_service.SetMaterial(part, 0, Asset(1), null);
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Is.Empty, "the object update carries the material; the viewer keeps an override across a material change, and there is none");
        }

        [Test]
        public void ApplyingAMaterialThatReplacesAnOverrideTellsTheViewerTheNewSetWhichIsEmptyHere()
        {
            // The viewer keeps the override of a face when the region sends a new material id (llviewerobject.cpp, setRenderMaterialID with local_origin false), so a region that drops
            // the override with the old material has to say so.
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            MockClientAPI viewer = Observer(part);

            m_service.SetMaterial(part, 0, Asset(2), null);
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
            Assert.That(Text(viewer.GenericStreamingMessagesSent[0]), Is.EqualTo("{'id':i" + Id(part) + ",'te':[],'od':[]}"));
        }

        [Test]
        public void RemovingTheLastOverrideSendsOneMessageWithAnEmptyTeAndNoMore()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            MockClientAPI viewer = Observer(part);

            m_service.SetOverride(part, 0, null);
            m_service.Flush();
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
            Assert.That(Text(viewer.GenericStreamingMessagesSent[0]), Is.EqualTo("{'id':i" + Id(part) + ",'te':[],'od':[]}"));
        }

        [Test]
        public void RemovingTheMaterialRemovesItsOverrideAndTheViewerIsToldSo()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            MockClientAPI viewer = Observer(part);

            m_service.SetMaterial(part, 0, UUID.Zero, null);
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent.Select(Text), Is.EqualTo(new[] { "{'id':i" + Id(part) + ",'te':[],'od':[]}" }));
        }

        // ---- coalescing, the budget, first in first out

        [Test]
        public void TwoThousandChangesToOnePrimInAnIntervalAreOneMessageWithTheLastState()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI viewer = Observer(part);

            for (int i = 0; i < 2000; i++)
                m_service.SetOverride(part, 0, Metal((i % 100) / 100f));
            m_service.SetOverride(part, 0, Metal(0.5f));
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1), "one message however many changes");
            Assert.That(Text(viewer.GenericStreamingMessagesSent[0]), Does.Contain("'mf':r0.5"));
        }

        [Test]
        public void ManyPrimsChangingManyTimesCostEachViewerOneMessageForEach()
        {
            SceneObjectPart[] parts = Enumerable.Range(0, 20).Select(_ => WithMaterial()).ToArray();
            MockClientAPI viewer = Observer(parts);

            for (int round = 0; round < 50; round++)
                foreach (SceneObjectPart part in parts)
                    m_service.SetOverride(part, 0, Metal((round + 1) / 100f));
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(20));
        }

        [Test]
        public void TheBudgetIsThirtyTwoMessagesAViewerAnIntervalUnlessTheOperatorSaysOtherwise()
        {
            Assert.That(m_service.Settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(32));
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "5"); });
            Assert.That(m_scene.GltfMaterials.Settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(5));
        }

        [Test]
        public void TheOperatorSBudgetIsWhatAViewerIsSent()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "5"); });
            SceneObjectPart[] parts = Linkset(20);
            MockClientAPI viewer = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));

            m_scene.GltfMaterials.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(5));
        }

        [Test]
        public void ALinksetOf255PrimsChangedAtOnceReachesAViewerWithinTheBudgetAnIntervalAndEveryPrimInTheEnd()
        {
            SceneObjectPart[] parts = Linkset(255);
            Assert.That(parts, Has.Length.EqualTo(255));
            MockClientAPI viewer = Observer(parts);

            foreach (SceneObjectPart part in parts)
                m_service.SetOverride(part, 0, Metal(0.25f));

            int intervals = 0;
            while (viewer.GenericStreamingMessagesSent.Count < 255 && intervals < 20)
            {
                int before = viewer.GenericStreamingMessagesSent.Count;
                m_service.Flush();
                intervals++;
                Assert.That(viewer.GenericStreamingMessagesSent.Count - before, Is.LessThanOrEqualTo(32), "interval " + intervals);
            }

            Assert.That(intervals, Is.EqualTo(8), "255 at 32 an interval");
            Assert.That(Told(viewer), Is.EquivalentTo(parts.Select(p => (int)p.LocalId)), "each prim exactly once");
            Assert.That(viewer.GenericStreamingMessagesSent.All(m => Text(m).Contains("'mf':r0.25")), Is.True);
            Assert.That(m_service.QueuedForViewers, Is.EqualTo(0));

            m_service.Flush();
            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(255), "and then nothing more");
        }

        [Test]
        public void EachViewerHasItsOwnBudget()
        {
            SceneObjectPart[] parts = Linkset(100);
            MockClientAPI one = Observer(parts);
            MockClientAPI two = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_service.SetOverride(part, 0, Metal(0.25f));

            m_service.Flush();

            Assert.That(one.GenericStreamingMessagesSent, Has.Count.EqualTo(32));
            Assert.That(two.GenericStreamingMessagesSent, Has.Count.EqualTo(32));
        }

        [Test]
        public void ThePrimsAreToldInTheOrderTheyWereQueuedAndALaterChangeWaitsBehindThem()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "2"); });
            SceneObjectPart[] parts = Linkset(8);
            MockClientAPI viewer = Observer(parts);

            foreach (SceneObjectPart part in parts.Take(6))
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));
            m_scene.GltfMaterials.Flush();                                     // two of the six are told, four wait
            m_scene.GltfMaterials.SetOverride(parts[6], 0, Metal(0.75f));      // a later change
            for (int i = 0; i < 6; i++)
                m_scene.GltfMaterials.Flush();

            List<int> told = Told(viewer);
            Assert.That(told, Has.Count.EqualTo(7));
            Assert.That(told.Last(), Is.EqualTo((int)parts[6].LocalId), "behind every one that was queued before it");
            Assert.That(told.Take(6), Is.EquivalentTo(parts.Take(6).Select(p => (int)p.LocalId)));
        }

        [Test]
        public void APrimThatChangesEveryIntervalDoesNotStarveTheOnesWaitingBehindIt()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "4"); });
            SceneObjectPart[] parts = Linkset(40);
            MockClientAPI viewer = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));

            for (int interval = 0; interval < 12; interval++)
            {
                m_scene.GltfMaterials.SetOverride(parts[0], 0, Metal(0.3f + interval / 100f));
                m_scene.GltfMaterials.Flush();
            }

            Assert.That(Told(viewer).Distinct().Count(), Is.EqualTo(40), "all of them were told, in twelve intervals of four");
        }

        [Test]
        public void APrimThatChangesWhileItWaitsIsToldOnceWithItsNewestSet()
        {
            SceneObjectPart[] parts = Linkset(100);
            MockClientAPI viewer = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_service.SetOverride(part, 0, Metal(0.25f));
            m_service.Flush();
            HashSet<int> told = Told(viewer).ToHashSet();
            SceneObjectPart waiting = parts.First(p => !told.Contains((int)p.LocalId));

            m_service.SetOverride(waiting, 0, Metal(0.6f));
            m_service.SetOverride(waiting, 0, Metal(0.7f));
            for (int intervals = 0; intervals < 10 && Told(viewer).Distinct().Count() < 100; intervals++)
                m_service.Flush();

            List<string> about = TextsFor(viewer, waiting);
            Assert.That(about, Has.Count.EqualTo(1));
            Assert.That(about[0], Does.Contain("'mf':r0.7"), "the set at its turn, not the one it was queued with");
        }

        [Test]
        public void AViewerEndsUpWithTheRightStateWhateverChangedWhileItWaited()
        {
            SceneObjectPart[] parts = Linkset(200);
            MockClientAPI viewer = Observer(parts);
            Random random = new Random(11);

            for (int interval = 0; interval < 30; interval++)
            {
                for (int change = 0; change < 60; change++)
                {
                    SceneObjectPart part = parts[random.Next(parts.Length)];
                    m_service.SetOverride(part, 0, random.Next(3) == 0 ? null : Metal(random.Next(1, 100) / 100f));
                }
                m_service.Flush();
                Assert.That(m_service.QueuedForViewers, Is.LessThanOrEqualTo(200), "nothing queues without bound");
            }
            for (int i = 0; i < 10; i++)
                m_service.Flush();

            foreach (SceneObjectPart part in parts)
            {
                string last = TextsFor(viewer, part).LastOrDefault();
                GltfOverride now = part.Shape.RenderMaterials.GetOverride(0);
                if (last == null)
                    Assert.That(now, Is.Null, "a prim the viewer was never told of is one that never had an override");
                else if (now == null)
                    Assert.That(FacesOf(last), Is.Empty, part.Name);
                else
                    Assert.That(last, Does.Contain("'mf':r" + now.Metallic.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)), part.Name);
            }
        }

        [Test]
        public void ASecondChangeInALaterIntervalIsAMessageOfItsOwn()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI viewer = Observer(part);
            m_service.SetOverride(part, 0, Metal(0.1f));
            m_service.Flush();
            m_service.SetOverride(part, 0, Metal(0.9f));
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent.Select(Text).Select(t => Regex.Match(t, @"'mf':(r[0-9.]+)").Groups[1].Value), Is.EqualTo(new[] { "r0.1", "r0.9" }));
        }

        // ---- the interval

        [Test]
        public void TheFrameLoopSendsOnceTheIntervalHasPassedAndNotBefore()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("UpdateIntervalMs", "200"); });
            SceneObjectPart part = Rez().RootPart;
            m_scene.GltfMaterials.SetMaterial(part, 0, Asset(1), null);
            MockClientAPI viewer = Observer(part);

            m_scene.GltfMaterials.OnFrame();     // the first frame is an interval after the start of time: it flushes, and nothing is waiting
            m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.5f));
            m_scene.GltfMaterials.OnFrame();
            Assert.That(viewer.GenericStreamingMessagesSent, Is.Empty, "inside the interval nothing is sent");

            System.Threading.Thread.Sleep(260);
            m_scene.GltfMaterials.OnFrame();
            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1), "after it, the change is sent");

            m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.6f));
            m_scene.GltfMaterials.OnFrame();
            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1), "and the next one waits for the next interval");
        }

        [Test]
        public void TheScenesFrameLoopRunsTheOverrideSend()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI viewer = Observer(part);
            m_service.SetOverride(part, 0, Metal(0.5f));

            // The scene calls OnFrame from its update events: reached through the method the frame loop calls.
            typeof(Scene).GetMethod("UpdateEvents", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_scene, null);

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(1));
        }

        // ---- the first send

        [Test]
        public void AViewerSentThePrimForTheFirstTimeIsToldItsSetOutsideTheBudget()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "2"); });
            SceneObjectPart[] parts = Linkset(10);
            foreach (SceneObjectPart part in parts)
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));
            m_scene.GltfMaterials.Flush();

            MockClientAPI arriving = Arriving(parts);

            Assert.That(arriving.GenericStreamingMessagesSent, Has.Count.EqualTo(10), "one for each prim it is sent, however small the budget");
            Assert.That(Told(arriving), Is.EquivalentTo(parts.Select(p => (int)p.LocalId)));
            Assert.That(m_scene.GltfMaterials.QueuedForViewers, Is.EqualTo(0), "nothing was queued for it");
            m_scene.GltfMaterials.Flush();
            Assert.That(arriving.GenericStreamingMessagesSent, Has.Count.EqualTo(10), "and nothing is repeated");
        }

        [Test]
        public void APrimWithNoOverrideSendsAnArrivingViewerNoMessage()
        {
            SceneObjectPart part = WithMaterial();
            SceneObjectPart plain = Rez().RootPart;

            MockClientAPI arriving = Arriving(part, plain);

            Assert.That(arriving.GenericStreamingMessagesSent, Is.Empty);
        }

        [Test]
        public void APrimWhoseOverrideWasRemovedSendsAnArrivingViewerNoMessage()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            m_service.SetOverride(part, 0, null);
            m_service.Flush();

            MockClientAPI arriving = Arriving(part);

            Assert.That(arriving.GenericStreamingMessagesSent, Is.Empty);
        }

        [Test]
        public void TheFirstSendMessageIsTheWholeSetOfThePrimAsItIsNow()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetMaterial(part, 1, Asset(1), null);
            m_service.SetOverride(part, 0, Metal(0.5f));
            m_service.SetOverride(part, 1, new GltfOverride { Roughness = 0.25f });

            MockClientAPI arriving = Arriving(part);

            Assert.That(arriving.GenericStreamingMessagesSent.Select(Text), Is.EqualTo(new[] { "{'id':i" + Id(part) + ",'te':[i0,i1],'od':[{'mf':r0.5},{'rf':r0.25}]}" }));
        }

        // ---- a worn attachment, and prims linked and unlinked (brief 17 review, finding 8: paths no test reached)

        [Test]
        public void AViewerSentAWornAttachmentForTheFirstTimeIsToldEachPrimsSetWithItsOwnLocalId()
        {
            SceneObjectPart[] parts = Linkset(3);
            for (int i = 0; i < parts.Length; i++)
                Assert.That(m_service.SetOverride(parts[i], 0, Metal(0.25f * (i + 1))), Is.EqualTo(GltfChange.Applied));
            m_service.Flush();
            SceneObjectPart root = parts[0].ParentGroup.RootPart;
            root.Shape.State = (byte)AttachmentPoint.Chest;   // worn: the root's state is the attachment point
            Assert.That(root.ParentGroup.IsAttachment, Is.True, "the premise");

            MockClientAPI arriving = Arriving(root);   // only the root is sent: the attachment branch of SendPartUpdate sends the whole object

            Assert.That(Told(arriving), Is.EquivalentTo(parts.Select(p => Id(p))), "each prim of the attachment is told, the child prims included");
            for (int i = 0; i < parts.Length; i++)
                Assert.That(TextsFor(arriving, parts[i]), Is.EqualTo(new[] { "{'id':i" + Id(parts[i]) + ",'te':[i0],'od':[{'mf':r" + (0.25f * (i + 1)).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "}]}" }), "its own set");
        }

        [Test]
        public void TwoPrimsWithOverridesLinkedIntoOneObjectAndThenUnlinkedAreEachToldToAViewerWithTheirOwnLocalIdAndSet()
        {
            SceneObjectPart a = WithMaterial();
            SceneObjectPart b = WithMaterial();
            SceneObjectGroup groupB = b.ParentGroup;
            m_service.SetOverride(a, 0, Metal(0.25f));
            m_service.SetOverride(b, 0, Metal(0.5f));
            MockClientAPI viewer = Observer(a, b);

            a.ParentGroup.LinkOtherGroupPrimsToThisGroup(groupB);
            Assert.That(b.ParentGroup, Is.SameAs(a.ParentGroup), "the premise: one object");
            viewer.GenericStreamingMessagesSent.Clear();
            m_service.SetOverride(a, 0, Metal(0.3f));
            m_service.SetOverride(b, 0, Metal(0.6f));
            m_service.Flush();

            Assert.That(TextsFor(viewer, a), Is.EqualTo(new[] { "{'id':i" + Id(a) + ",'te':[i0],'od':[{'mf':r0.3}]}" }), "linked: the root's own set");
            Assert.That(TextsFor(viewer, b), Is.EqualTo(new[] { "{'id':i" + Id(b) + ",'te':[i0],'od':[{'mf':r0.6}]}" }), "linked: the child's own set, under its own id");
            Assert.That(Id(a), Is.Not.EqualTo(Id(b)));

            a.ParentGroup.DelinkFromGroup(b, true, true);
            Assert.That(b.ParentGroup, Is.Not.SameAs(a.ParentGroup), "the premise: two objects again");
            viewer.GenericStreamingMessagesSent.Clear();
            m_service.SetOverride(a, 0, Metal(0.35f));
            m_service.SetOverride(b, 0, Metal(0.65f));
            m_service.Flush();

            Assert.That(TextsFor(viewer, a), Is.EqualTo(new[] { "{'id':i" + Id(a) + ",'te':[i0],'od':[{'mf':r0.35}]}" }), "unlinked: the same prim, its own set");
            Assert.That(TextsFor(viewer, b), Is.EqualTo(new[] { "{'id':i" + Id(b) + ",'te':[i0],'od':[{'mf':r0.65}]}" }), "unlinked: and the other under its own id");
            Assert.That(m_service.QueuedForViewers, Is.EqualTo(0));
        }

        // ---- a prim that goes, a viewer that goes

        [Test]
        public void APrimThatIsDeletedWhileWaitingIsNotSentAndDoesNotLinger()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "1"); });
            SceneObjectPart[] keep = Linkset(5);
            SceneObjectGroup goneGroup = Rez();
            SceneObjectPart gone = goneGroup.RootPart;
            m_scene.GltfMaterials.SetMaterial(gone, 0, Asset(1), null);
            MockClientAPI viewer = Observer(keep.Concat(new[] { gone }).ToArray());
            foreach (SceneObjectPart part in keep.Concat(new[] { gone }))
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));

            goneGroup.DeleteGroup(true);
            for (int i = 0; i < 12; i++)
                m_scene.GltfMaterials.Flush();

            Assert.That(Told(viewer), Does.Not.Contain((int)gone.LocalId));
            Assert.That(Told(viewer).Distinct().Count(), Is.EqualTo(5));
            Assert.That(m_scene.GltfMaterials.QueuedForViewers, Is.EqualTo(0));
        }

        [Test]
        public void APrimDeletedInTheSameIntervalAsItsChangeCostsNothing()
        {
            SceneObjectGroup group = Rez();
            m_service.SetMaterial(group.RootPart, 0, Asset(1), null);
            MockClientAPI viewer = Observer(group.RootPart);

            m_service.SetOverride(group.RootPart, 0, Metal(0.5f));
            group.DeleteGroup(true);
            m_service.Flush();

            Assert.That(viewer.GenericStreamingMessagesSent, Is.Empty);
            Assert.That(m_service.QueuedForViewers, Is.EqualTo(0));
        }

        [Test]
        public void TheQueueOfAViewerThatLeavesIsDropped()
        {
            SceneObjectPart[] parts = Linkset(100);
            MockClientAPI viewer = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_service.SetOverride(part, 0, Metal(0.25f));
            m_service.Flush();
            Assert.That(m_service.QueuedForViewers, Is.GreaterThan(0));

            m_scene.SceneContents.RemoveScenePresence(viewer.AgentId);
            m_service.Flush();

            Assert.That(m_service.QueuedForViewers, Is.EqualTo(0));
        }

        [Test]
        public void AChildUnlinkedWhileItsMessageWaitsIsToldItsSetAtMostOnceAndNothingLingers()
        {
            Make(c => { c.AddConfig("PbrMaterials").Set("MaxMessagesPerViewerPerInterval", "1"); });
            SceneObjectPart[] parts = Linkset(4);
            SceneObjectGroup group = parts[0].ParentGroup;
            SceneObjectPart child = parts.First(p => p != group.RootPart);
            MockClientAPI viewer = Observer(parts);
            foreach (SceneObjectPart part in parts)
                m_scene.GltfMaterials.SetOverride(part, 0, Metal(0.25f));
            m_scene.GltfMaterials.Flush();

            group.DelinkFromGroup(child, true, true);
            for (int i = 0; i < 6; i++)
                m_scene.GltfMaterials.Flush();

            Assert.That(m_scene.GltfMaterials.QueuedForViewers, Is.EqualTo(0));
            Assert.That(TextsFor(viewer, child).Count, Is.LessThanOrEqualTo(1), "told at most once");
            Assert.That(Told(viewer).Distinct().Count(), Is.LessThanOrEqualTo(4));
            Assert.That(child.Shape.RenderMaterials.GetOverrides(), Has.Count.EqualTo(1), "the unlinked prim keeps its own override");
        }

        // ---- the refusal's echo

        [Test]
        public void ARefusedRequestPutsTheOverrideOfThePrimBackForTheAskerAndForNoOneElse()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            MockClientAPI asker = Observer(part);
            MockClientAPI bystander = Observer(part);

            m_service.SendAsItIs(asker.AgentId, part);

            Assert.That(asker.GenericStreamingMessagesSent.Select(Text), Is.EqualTo(new[] { "{'id':i" + Id(part) + ",'te':[i0],'od':[{'mf':r0.5}]}" }));
            Assert.That(bystander.GenericStreamingMessagesSent, Is.Empty);
        }

        [Test]
        public void ARefusedRequestForAPrimWithNoOverrideTellsTheAskerAnEmptySetWhichClearsItsPrediction()
        {
            SceneObjectPart part = WithMaterial();
            MockClientAPI asker = Observer(part);

            m_service.SendAsItIs(asker.AgentId, part);

            Assert.That(asker.GenericStreamingMessagesSent.Select(Text), Is.EqualTo(new[] { "{'id':i" + Id(part) + ",'te':[],'od':[]}" }));
        }

        [Test]
        public void TheRefusalSendsNothingToAViewerThatWasNeverSentThePrim()
        {
            SceneObjectPart part = WithMaterial();
            m_service.SetOverride(part, 0, Metal(0.5f));
            MockClientAPI stranger = Observer();

            m_service.SendAsItIs(stranger.AgentId, part);
            m_service.SendAsItIs(stranger.AgentId, null);

            Assert.That(stranger.GenericStreamingMessagesSent, Is.Empty);
        }

        // ---- the observer's limits, on every message

        [Test]
        public void EveryMessageObeysTheFourObserverLimitsForSetsTheServiceAccepts()
        {
            SceneObjectPart part = Rez().RootPart;
            m_service.SetMaterial(part, -1, Asset(1), null);
            MockClientAPI viewer = Observer(part);

            GltfOverride heavy = new GltfOverride
            {
                BaseColorTexture = Guid.NewGuid(), NormalTexture = Guid.NewGuid(), MetallicRoughnessTexture = Guid.NewGuid(), EmissiveTexture = Guid.NewGuid(),
                BaseColor = new[] { 0.123456789f, 0.234567891f, 0.345678912f, 0.456789123f }, Metallic = 0.891234567f, AlphaMode = 2, DoubleSided = true,
            };
            m_service.SetOverride(part, -1, heavy);
            m_service.Flush();
            m_service.SetOverride(part, 2, new GltfOverride { AlphaMode = 1 });
            m_service.Flush();
            m_service.SendAsItIs(viewer.AgentId, part);

            Assert.That(viewer.GenericStreamingMessagesSent, Has.Count.EqualTo(3));
            AssertObeysTheObserversLimits(viewer, 6);
        }

        [Test]
        public void EveryMessageObeysTheFourObserverLimitsForAStoredSetFromAHostileArchive()
        {
            // A set that never passed the service's checks: a face past 45, an alpha mode of nine and of minus four, a number that is not a number, two records for one face, and so much
            // on each of the 45 faces of a prim of 45 that the whole would not fit the viewer's buffer. (The reader drops what it can on load; this holds the limits at the send site alone.)
            m_service.FaceCountOf = _ => 45;
            SceneObjectPart part = Rez().RootPart;
            List<GltfOverride> hostile = new List<GltfOverride>();
            for (uint face = 0; face < 45; face++)
            {
                hostile.Add(new GltfOverride
                {
                    Face = face,
                    BaseColorTexture = Guid.NewGuid(), NormalTexture = Guid.NewGuid(), MetallicRoughnessTexture = Guid.NewGuid(), EmissiveTexture = Guid.NewGuid(),
                    BaseColor = new[] { 0.123456789f, 0.234567891f, 0.345678912f, 0.456789123f }, Emissive = new[] { 0.567891234f, 0.678912345f, 0.789123456f },
                    Metallic = 0.891234567f, Roughness = 0.912345678f, AlphaMode = face % 2 == 0 ? 9 : -4, AlphaCutoff = 0.123456789f, DoubleSided = true,
                });
            }
            hostile.Add(new GltfOverride { Face = 60, Metallic = 0.5f });
            hostile.Add(new GltfOverride { Face = 3, Metallic = float.NaN });
            hostile.Add(new GltfOverride { Face = 4, Metallic = 0.5f });
            hostile.Add(new GltfOverride { Face = 4, Metallic = 0.25f });
            PlantOverrides(part, hostile);

            MockClientAPI arriving = Arriving(part);
            m_service.SendAsItIs(arriving.AgentId, part);

            Assert.That(arriving.GenericStreamingMessagesSent, Has.Count.EqualTo(2), "the first send, and the refusal's echo");
            AssertObeysTheObserversLimits(arriving, 45);
            Assert.That(arriving.GenericStreamingMessagesSent[0].Data.Length, Is.GreaterThan(1000), "something was sent: the set was cut to fit, not dropped");
        }

        [Test]
        public void EveryMessageObeysTheLimitsForAPrimWithFewerFacesThanAHostileSetNames()
        {
            SceneObjectPart part = WithMaterial();          // a box: six faces
            PlantOverrides(part, new List<GltfOverride> { new GltfOverride { Face = 2, Metallic = 0.5f }, new GltfOverride { Face = 7, Metallic = 0.5f }, new GltfOverride { Face = 44, Metallic = 0.5f } });

            MockClientAPI arriving = Arriving(part);

            Assert.That(arriving.GenericStreamingMessagesSent.Select(Text), Is.EqualTo(new[] { "{'id':i" + Id(part) + ",'te':[i2],'od':[{'mf':r0.5}]}" }));
            AssertObeysTheObserversLimits(arriving, 6);
        }

        private static void PlantOverrides(SceneObjectPart part, List<GltfOverride> overrides)
        {
            RenderMaterials render = part.Shape.RenderMaterials ?? (part.Shape.RenderMaterials = new RenderMaterials());
            typeof(RenderMaterials).GetProperty("Overrides", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(render, overrides);
        }
    }
}
