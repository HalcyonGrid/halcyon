using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 85 item 3: the 256-hull cap keeps its behaviour (a child linked past it stays in the link set and out of the body; making 257 boxes physical at once is refused whole; a stored physical object
    /// over the cap rezzes with its first 256 hulls) and says so differently: one warning for a link, however many of its children were left out, and a warning that counts them. What a whole refusal
    /// says is as it was.
    /// </summary>
    public partial class JoltPrimTests
    {
        private sealed class CapEvents
        {
            public readonly List<int> LeftOut = new List<int>();
            public readonly List<string> Refused = new List<string>();

            public CapEvents(JoltPrim root)
            {
                root.OnChildrenLeftOut += count => { lock (LeftOut) LeftOut.Add(count); };
                root.OnComplexityError += message => { lock (Refused) Refused.Add(message); };
            }
        }

        [Test]
        public void ALinkOf300BoxesPastTheCapGivesOneWarningThatCountsTheChildrenLeftOut()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 300, true, new Vector3(100f, 100f, Ground + 40f));
            CapEvents events = new CapEvents(parts[0]);

            LinkAsBatch(parts);
            WaitFor(parts[0]);

            Assert.That(events.LeftOut, Is.EqualTo(new[] { 44 }), "one warning, 299 children, 255 of them in: 44 are not");
            Assert.That(events.Refused, Is.Empty, "this is not a refusal of the whole object");
        }

        [Test]
        public void ALinkPastTheCapKeepsTheChildrenInTheSetAndOutOfTheBody()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 300, true, new Vector3(100f, 100f, Ground + 40f));

            LinkAsBatch(parts);
            WaitFor(parts[0]);

            SetState state = StateOf(parts, 100f, 100f);
            Assert.That(state.Children, Is.EqualTo(299), "all of them are children of the link set");
            Assert.That(state.Complexity, Is.EqualTo(256), "256 hulls in the body");
            Assert.That(state.Attached.Count(a => a), Is.EqualTo(256), "the root and 255 children");
            Assert.That(state.Attached.Skip(256).All(a => !a), Is.True, "the children left out are the last ones in link order");
            Assert.That(parts[0].Mass, Is.EqualTo(256 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent, "the mass of the 256 in the body");
        }

        [Test]
        public void TwoLinksPastTheCapGiveTwoWarningsOneForEach()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 262, true, new Vector3(100f, 100f, Ground + 40f));
            CapEvents events = new CapEvents(parts[0]);
            JoltPrim[] firstLot = parts.Take(257).ToArray();   // root + 256 children: the last child does not fit

            LinkAsBatch(firstLot);
            WaitFor(parts[0]);
            for (int i = 257; i < 262; i++)
                parts[i].LinkToNewParent(parts[0], CellOf(i, 262), Quaternion.Identity);
            WaitForChildren(parts[0], 261);
            WaitFor(parts[0]);

            Assert.That(events.LeftOut, Is.EqualTo(new[] { 1, 5 }));
        }

        [Test]
        public void ALinkThatFitsGivesNoWarning()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 256, true, new Vector3(100f, 100f, Ground + 40f));
            CapEvents events = new CapEvents(parts[0]);

            LinkAsBatch(parts);
            WaitFor(parts[0]);

            Assert.That(events.LeftOut, Is.Empty);
            Assert.That(events.Refused, Is.Empty);
        }

        [Test]
        public void ALinkInABatchThatIsOpenGivesItsWarningWhenTheBatchEnds()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Hollow, 14, true, new Vector3(100f, 100f, Ground + 40f));   // 22 hulls each: 11 fit
            CapEvents events = new CapEvents(parts[0]);

            parts[0].BeginLinkBatch();
            for (int i = 1; i < 14; i++)
            {
                parts[i].LinkToNewParent(parts[0], CellOf(i, 14), Quaternion.Identity);
                WaitForLink(parts[0], parts[i]);
            }

            Assert.That(events.LeftOut, Is.Empty, "the batch is not over");
            parts[0].EndLinkBatch();
            WaitFor(parts[0]);

            Assert.That(events.LeftOut, Is.EqualTo(new[] { 3 }), "14 parts of 22 hulls: 11 in the body, 3 out");
        }

        [Test]
        public void MakingBoxesPhysicalPastTheCapIsRefusedWholeAndSaysWhatItSaid()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 257, false, new Vector3(100f, 100f, Ground + 40f));
            LinkAsBatch(parts);
            WaitFor(parts[0]);
            CapEvents events = new CapEvents(parts[0]);

            m_scene.AddPhysicsActorTaint(parts[0], TaintType.MadeDynamic);
            WaitFor(parts[0]);

            Assert.That(events.Refused, Is.EqualTo(new[] { "(257 of 256 convex hulls)" }), "one refusal, the hulls of the whole set, as before");
            Assert.That(events.LeftOut, Is.Empty);
            Assert.That(parts[0].IsPhysical, Is.False, "the set stays as it was");
            Assert.That(parts[0].ChildShapes.Count, Is.EqualTo(256), "and keeps its children");
        }

        [Test]
        public void AStoredPhysicalObjectOverTheCapRezzesWithItsFirst256Hulls()
        {
            List<BulkShapeData> shapes = new List<BulkShapeData>();
            for (int i = 0; i < 300; i++)
            {
                PrimitiveBaseShape pbs = FormShape(PartForm.Box);
                shapes.Add(new BulkShapeData
                {
                    Pbs = pbs,
                    Position = i == 0 ? new Vector3(100f, 100f, Ground + 40f) : CellOf(i, 300),
                    Rotation = Quaternion.Identity,
                    Size = pbs.Scale,
                    Material = Material.WOOD,
                    PartName = "part",
                });
            }

            m_scene.BulkAddPrimShapes(shapes, JoltScene.AddPrimShapeFlags.Physical);
            JoltPrim root = shapes[0].OutActor;
            WaitFor(root);

            int attached = 0;
            RunSync(scene => attached = root.ChildShapes.Values.Count(s => s.Attached));
            Assert.That(root.TotalComplexity, Is.EqualTo(256));
            Assert.That(attached, Is.EqualTo(255), "the root and 255 children are in the body");
            Assert.That(root.ChildShapes.Count, Is.EqualTo(299));
            Assert.That(root.IsPhysical, Is.True);
        }
    }
}
