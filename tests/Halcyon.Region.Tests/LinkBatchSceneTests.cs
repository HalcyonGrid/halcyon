using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Framework.Geom;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 85 item 2: the scene layer links a batch of groups in one pass (link numbers, bounding box, prim weights, the scripted flag and the updates were worked out for every group, over every
    /// prim linked so far, which made a link of N prims cost N times the set). What a resident or a script sees must not change: the link numbers (llGetLinkNumber, llGetLinkName, llGetNumberOfPrims), the
    /// order the prims come in, the bounding box and the weights. The golden text below was taken from the code before the change, for the same inputs; the equality tests compare the batch with the
    /// groups linked one at a time, which is what a link did.
    /// </summary>
    [TestFixture]
    public class LinkBatchSceneTests
    {
        private Scene m_scene;
        private UUID m_owner;
        private int m_next;

        [SetUp]
        public void Setup()
        {
            m_scene = SceneHelper.CreateFullScene(19262, 1000, 1000);
            m_owner = UUID.Random();
            m_next = 1;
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

        /// <summary>Prim identifiers are fixed, so that the order the prims of a group come in (a hash order) is the same in every run.</summary>
        private UUID NextId()
        {
            return new UUID("00000000-0000-0000-0000-" + (m_next++).ToString("D12"));
        }

        private SceneObjectGroup Group(string name, int parts, Vector3 at, bool scripted = false)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, at, Quaternion.Identity, Vector3.Zero, false);
            root.UUID = NextId();
            root.Name = name;
            root.OwnerID = m_owner;
            root.NextOwnerMask = 0x2000;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
            {
                PrimitiveBaseShape childShape = PrimitiveBaseShape.CreateBox();
                childShape.Scale = new Vector3(0.5f, 0.5f * i, 0.5f);
                SceneObjectPart child = new SceneObjectPart(m_owner, childShape, at + new Vector3(i, 0f, 0f), Quaternion.Identity, Vector3.Zero, false);
                child.UUID = NextId();
                child.Name = name + "." + i;
                child.OwnerID = m_owner;
                group.AddPart(child);
            }

            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static string F(float v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static string V(Vector3 v)
        {
            return F(v.X) + "," + F(v.Y) + "," + F(v.Z);
        }

        /// <summary>Everything about a linked group that a script or a viewer reads.</summary>
        private static string Describe(SceneObjectGroup group)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("parts=" + group.PartCount + " root=" + group.RootPart.Name + " rootLink=" + group.RootPart.LinkNum);
            text.AppendLine("enumeration=" + string.Join(" ", group.GetParts().Select(p => p.Name)));
            text.AppendLine("byLinkNumber=" + string.Join(" ", Enumerable.Range(0, group.PartCount + 2).Select(n => n + ":" + (group.GetLinkNumPart(n)?.Name ?? "-"))));
            foreach (SceneObjectPart part in group.GetParts().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                text.AppendLine(part.Name + " link=" + part.LinkNum + " parent=" + (part.ParentID == group.RootPart.LocalId ? "root" : part.ParentID.ToString()) + " offset=" + V(part.OffsetPosition)
                    + " group=" + V(part.GroupPosition) + " next=" + part.NextOwnerMask + " owner=" + part.OwnerMask);
            }

            Box box = group.BoundingBox();
            text.AppendLine("box center=" + V(box.Center) + " size=" + V(box.Size));
            text.AppendLine("weights server=" + F(group.ServerWeight) + " streaming=" + F(group.StreamingCost) + " land=" + group.LandImpact + " scripted=" + group.IsScripted);
            return text.ToString();
        }

        private SceneObjectGroup LinkInOrder(IList<SceneObjectGroup> others, SceneObjectGroup root, bool asBatch)
        {
            if (asBatch)
                root.LinkOtherGroupsPrimsToThisGroup(others.ToList());
            else
                foreach (SceneObjectGroup other in others)
                    root.LinkOtherGroupPrimsToThisGroup(other);
            return root;
        }

        private (SceneObjectGroup root, List<SceneObjectGroup> others) Mixed()
        {
            SceneObjectGroup root = Group("root", 3, new Vector3(100f, 100f, 40f));
            List<SceneObjectGroup> others = new List<SceneObjectGroup>
            {
                Group("a", 1, new Vector3(103f, 100f, 40f)),
                Group("b", 4, new Vector3(106f, 100f, 40f)),
                Group("c", 1, new Vector3(110f, 100f, 40f)),
                Group("d", 2, new Vector3(112f, 100f, 41f)),
            };
            return (root, others);
        }

        /// <summary>The same set linked one group at a time, as the link was done before, and as one batch: the same.</summary>
        [Test]
        public void ABatchGivesTheSameLinkSetAsLinkingTheGroupsOneAtATime()
        {
            var one = Mixed();
            string oneAtATime = Describe(LinkInOrder(one.others, one.root, false));

            var batch = Mixed();
            string asBatch = Describe(LinkInOrder(batch.others, batch.root, true));

            // the two sets are made of different prims (own identifiers) of the same names in the same places: only the names and numbers are compared
            Assert.That(asBatch, Is.EqualTo(oneAtATime));
        }

        [Test]
        public void ABatchOfOneGroupIsTheLinkOfOneGroup()
        {
            SceneObjectGroup root = Group("root", 2, new Vector3(100f, 100f, 40f));
            SceneObjectGroup other = Group("other", 3, new Vector3(103f, 100f, 40f));
            root.LinkOtherGroupPrimsToThisGroup(other);

            Assert.That(root.PartCount, Is.EqualTo(5));
            Assert.That(root.GetLinkNumPart(1), Is.SameAs(root.RootPart));
            Assert.That(root.GetLinkNumPart(2).Name, Is.EqualTo("other"), "the group that came in is numbered before the prims that were there");
            Assert.That(Enumerable.Range(1, 5).Select(n => root.GetLinkNumPart(n)).Distinct().Count(), Is.EqualTo(5), "five prims, five numbers");
        }

        // What the code gave before the change, for the groups of Mixed() (identifiers are fixed, so the order of the prims inside a group is the same in every run).
        private const string Golden =
            "parts=11 root=root rootLink=1\n" +
            "enumeration=root root.1 root.2 a b b.1 b.2 b.3 c d d.1\n" +
            "byLinkNumber=0:- 1:root 2:d 3:d.1 4:c 5:b 6:b.1 7:b.2 8:b.3 9:a 10:root.1 11:root.2 12:-\n" +
            "a link=9 parent=root offset=3,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "b link=5 parent=root offset=6,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "b.1 link=6 parent=root offset=6,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "b.2 link=7 parent=root offset=6,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "b.3 link=8 parent=root offset=6,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "c link=4 parent=root offset=10,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "d link=2 parent=root offset=12,0,1 group=100,100,40 next=8192 owner=647168\n" +
            "d.1 link=3 parent=root offset=12,0,1 group=100,100,40 next=8192 owner=647168\n" +
            "root link=1 parent=0 offset=0,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "root.1 link=10 parent=root offset=0,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "root.2 link=11 parent=root offset=0,0,0 group=100,100,40 next=8192 owner=647168\n" +
            "box center=106,100,40.5 size=13,1.5,2\n" +
            "weights server=11 streaming=11 land=11 scripted=False\n";

        [Test]
        public void TheLinkNumbersOrderBoxAndWeightsAreWhatTheOneAtATimeCodeGave()
        {
            var set = Mixed();
            string actual = Describe(LinkInOrder(set.others, set.root, true)).Replace("\r\n", "\n"); // Describe ends its lines with the platform newline
            if (Environment.GetEnvironmentVariable("HALCYON_PRINT_GOLDEN") != null) Console.WriteLine("GOLDEN-BEGIN\n" + actual + "GOLDEN-END");
            Assert.That(actual, Is.EqualTo(Golden.Replace("\r\n", "\n")));
        }

        [Test]
        public void TheBoundingBoxAndWeightsAreWorkedOutOnceForTheBatchAndMatchTheOneAtATimeOnes()
        {
            var one = Mixed();
            LinkInOrder(one.others, one.root, false);
            Box expectedBox = one.root.BoundingBox();

            var batch = Mixed();
            LinkInOrder(batch.others, batch.root, true);
            Box box = batch.root.BoundingBox();

            Assert.That(V(box.Center), Is.EqualTo(V(expectedBox.Center)));
            Assert.That(V(box.Size), Is.EqualTo(V(expectedBox.Size)));
            Assert.That(batch.root.ServerWeight, Is.EqualTo(one.root.ServerWeight));
            Assert.That(batch.root.StreamingCost, Is.EqualTo(one.root.StreamingCost));
            Assert.That(batch.root.LandImpact, Is.EqualTo(one.root.LandImpact));
        }

        // The count, not the time: the weights, the bounding box and the numbers are worked out once for a batch.
        [Test]
        public void TheWeightsAreWorkedOutOnceForABatch()
        {
            SceneObjectGroup root = Group("root", 2, new Vector3(100f, 100f, 40f));
            List<SceneObjectGroup> others = Enumerable.Range(0, 30).Select(i => Group("p" + i, 1, new Vector3(101f + i * 0.5f, 100f, 40f))).ToList();
            int before = root.PrimWeightRecalculations;

            root.LinkOtherGroupsPrimsToThisGroup(others);

            Assert.That(root.PrimWeightRecalculations - before, Is.EqualTo(1), "once for the 30 groups");
        }

        [Test]
        public void ALargeBatchIsNumberedWithoutGapsAndEveryGroupIsGoneFromTheScene()
        {
            SceneObjectGroup root = Group("root", 2, new Vector3(100f, 100f, 40f));
            List<SceneObjectGroup> others = Enumerable.Range(0, 60).Select(i => Group("p" + i, 1 + i % 3, new Vector3(101f + i * 0.5f, 100f, 40f))).ToList();
            int total = 2 + others.Sum(g => g.PartCount);

            root.LinkOtherGroupsPrimsToThisGroup(others);

            Assert.That(root.PartCount, Is.EqualTo(total));
            List<int> numbers = root.GetParts().Select(p => p.LinkNum).OrderBy(n => n).ToList();
            Assert.That(numbers, Is.EqualTo(Enumerable.Range(1, total).ToList()), "every number from 1 to the count, once");
            foreach (SceneObjectGroup other in others)
                Assert.That(other.IsDeleted, Is.True, "the group that was taken in is gone");
        }

        [Test]
        public void TheLastGroupOfABatchIsNumberedFirstAsLinkingThemOneAtATimeDid()
        {
            SceneObjectGroup root = Group("root", 1, new Vector3(100f, 100f, 40f));
            SceneObjectGroup first = Group("first", 1, new Vector3(101f, 100f, 40f));
            SceneObjectGroup second = Group("second", 1, new Vector3(102f, 100f, 40f));
            SceneObjectGroup third = Group("third", 1, new Vector3(103f, 100f, 40f));

            root.LinkOtherGroupsPrimsToThisGroup(new List<SceneObjectGroup> { first, second, third });

            Assert.That(root.GetLinkNumPart(1).Name, Is.EqualTo("root"));
            Assert.That(root.GetLinkNumPart(2).Name, Is.EqualTo("third"));
            Assert.That(root.GetLinkNumPart(3).Name, Is.EqualTo("second"));
            Assert.That(root.GetLinkNumPart(4).Name, Is.EqualTo("first"));
        }

        [Test]
        public void ARootThatWasAlreadyLinkedKeepsItsOrderAfterTheNewPrims()
        {
            SceneObjectGroup root = Group("root", 3, new Vector3(100f, 100f, 40f));
            string[] before = Enumerable.Range(1, 3).Select(n => root.GetLinkNumPart(n)?.Name).ToArray();
            List<SceneObjectGroup> others = new List<SceneObjectGroup> { Group("x", 1, new Vector3(103f, 100f, 40f)), Group("y", 2, new Vector3(105f, 100f, 40f)) };

            root.LinkOtherGroupsPrimsToThisGroup(others);

            // the prims that were there are moved up by the three that came in, in the order they had
            Assert.That(root.GetLinkNumPart(1).Name, Is.EqualTo(before[0]));
            Assert.That(root.GetLinkNumPart(5).Name, Is.EqualTo(before[1]));
            Assert.That(root.GetLinkNumPart(6).Name, Is.EqualTo(before[2]));
        }
    }
}
