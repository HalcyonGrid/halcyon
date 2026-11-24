using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-physical-setters.txt: the 96 cases of Second Life's probe of the position, rotation and size setters (brief 72, measured on the beta grid, 2026-11-24), for the
    /// 26 setter calls it measured in each of three states (H, a physical cube hovering; G, a physical cube resting on the ground; N, a cube that is not physical). The measurement:
    /// <b>on a physical object that nobody has selected, none of them does anything</b>: no move, no turn, no resize, no change of speed, the object stays physical, <c>llSetRegionPos</c>
    /// answers 0; on a cube that is not physical every one acts at once and <c>llSetRegionPos</c> answers 1. The forced delays are those of the same calls on the other state. The scripting layer
    /// decides (<c>LSLSystemAPI.IsFreePhysicalRoot</c>); what H against G adds (buoyancy, the ground) is the physics layer's and does not reach the script call, so both states replay on one
    /// body. The five controls the file also holds (<c>llMoveToTarget</c>, <c>llApplyImpulse</c>, <c>llSetTorque</c>, <c>llRotLookAt</c>, <c>llLookAt</c>) need a stepped scene:
    /// tests/Halcyon.Physics.Tests (<c>JoltPrimTests.PhysicalControls</c>) replays them, and the non-physical state of them is replayed here. ADR physics/0005, Amendment 2026-11-24.
    /// </summary>
    [TestFixture]
    public class LslPhysicalSettersTests : LslGapFixture
    {
        private static readonly Vector3 Start = new Vector3(100f, 100f, 40f);
        private static readonly Vector3 CubeSize = new Vector3(0.521f, 0.581f, 0.567f);
        private static readonly Quaternion StartRotation = Quaternion.CreateFromEulers(0.3f, -0.4f, 1.66f);   // the probe's cube did not start unturned either

        public sealed class Case
        {
            public string Id, State, Call, Arg, Ret;
            public float Delay, P0, P3, A0, A3, SpeedChange;
            public Vector3 Size;
            public float Mass0, Mass1;
            public string CallId { get { return Id.Substring(2); } }
            public override string ToString() { return Id; }
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        private static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

        private static IEnumerable<Case> Rows()
        {
            string path = Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures/lsl-physical-setters.txt");
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] c = line.Split('\t');
                float[] size = c[10].Trim('<', '>').Split(',').Select(F).ToArray();
                yield return new Case
                {
                    Id = c[0], State = c[0].Substring(0, 1), Call = c[1], Arg = c[2], Ret = c[3], Delay = F(c[4]), P0 = F(c[5]), P3 = F(c[6]), A0 = F(c[7]), A3 = F(c[8]), SpeedChange = F(c[9]),
                    Size = new Vector3(size[0], size[1], size[2]), Mass0 = F(c[11]), Mass1 = F(c[12]),
                };
            }
        }

        private static readonly string[] Controls = { "mt-1m", "mt-5m", "imp", "tq", "rla", "la" };

        private static IEnumerable<Case> SetterCases()
        {
            return Rows().Where(c => !Controls.Contains(c.CallId));
        }

        private static IEnumerable<Case> PhysicalSetterCases() { return SetterCases().Where(c => c.State != "N"); }
        private static IEnumerable<Case> NonPhysicalSetterCases() { return SetterCases().Where(c => c.State == "N"); }
        private static IEnumerable<Case> NonPhysicalControlCases() { return Rows().Where(c => c.State == "N" && Controls.Contains(c.CallId)); }

        private SceneObjectPart CubeInScene(bool physical)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = CubeSize;
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            SceneObjectPart part = new SceneObjectPart(Owner, shape, Start, StartRotation, Vector3.Zero, false);
            part.Name = "Cube";
            part.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            if (physical) part.AddFlag(PrimFlags.Physics);   // as an object stored physical is loaded
            World.AddNewSceneObject(group, false);
            if (physical)
            {
                Assert.That(part.PhysActor, Is.Not.Null, "the setup: the object has a physics body");
                Assert.That(part.PhysActor.IsPhysical, Is.True, "the setup: and it is physical");
            }
            return part;
        }

        /// <summary>The script of a case: the one call, as the probe makes it. A position asked for is the start plus d along +X; a rotation asked for is the turn times the start rotation.</summary>
        private static string Script(string callId)
        {
            string[] parts = callId.Split('-');
            string kind = parts[0];
            string arg = parts.Length > 1 ? parts[1] : "";
            string target = "";
            string turn = "";
            if (arg.EndsWith("m"))
                target = "llGetPos() + <" + arg.TrimEnd('m') + ".0, 0, 0>";
            else if (arg.StartsWith("z") || arg.StartsWith("x"))
                turn = "llAxisAngle2Rot(" + (arg[0] == 'z' ? "<0, 0, 1>" : "<1, 0, 0>") + ", " + arg.Substring(1) + ".0 * DEG_TO_RAD) * llGetRot()";

            string call;
            switch (kind)
            {
                case "sp": call = "llSetPos(" + target + ");"; break;
                case "rp": call = "r = llSetRegionPos(" + target + ");"; break;
                case "pp": call = "llSetPrimitiveParams([PRIM_POSITION, " + target + "]);"; break;
                case "pl": call = "llSetPrimitiveParams([PRIM_POS_LOCAL, " + target + "]);"; break;
                case "lp": call = "llSetLinkPrimitiveParams(LINK_THIS, [PRIM_POSITION, " + target + "]);"; break;
                case "lf": call = "llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_POSITION, " + target + "]);"; break;
                case "sr": call = "llSetRot(" + turn + ");"; break;
                case "lr": call = "llSetLocalRot(" + turn + ");"; break;
                case "pr": call = "llSetPrimitiveParams([PRIM_ROTATION, " + turn + "]);"; break;
                case "pq": call = "llSetPrimitiveParams([PRIM_ROT_LOCAL, " + turn + "]);"; break;
                case "lq": call = "llSetLinkPrimitiveParams(LINK_THIS, [PRIM_ROTATION, " + turn + "]);"; break;
                case "lg": call = "llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_ROTATION, " + turn + "]);"; break;
                case "sz": call = "llSetPrimitiveParams([PRIM_SIZE, <0.5, 0.5, 1.0>]);"; break;
                case "mt": call = "llMoveToTarget(llGetPos() + <" + arg.TrimEnd('m') + ".0, 0, 0>, 0.3);"; break;
                case "imp": call = "llApplyImpulse(<3.4, 0, 0>, FALSE);"; break;
                case "tq": call = "llSetTorque(<0, 0, 0.17>, FALSE);"; break;
                case "rla": call = "llRotLookAt(llAxisAngle2Rot(<0, 0, 1>, PI_BY_TWO) * llGetRot(), 1.0, 0.4);"; break;
                case "la": call = "llLookAt(llGetPos() + <0, 5, 0>, 1.0, 0.4);"; break;
                default: throw new ArgumentException(callId);
            }
            return "integer r = -1; default { state_entry() { " + call + " } }";
        }

        private static float TurnDegrees(Quaternion a, Quaternion b)
        {
            Quaternion d = a * Quaternion.Inverse(b);
            float s = Math.Min(1f, Math.Abs(d.W) / (float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z + d.W * d.W));
            return (float)(2.0 * Math.Acos(s) * 180.0 / Math.PI);
        }

        /// <summary>What the region was asked to do: where it was asked to put the group (the test scene has no parcel, so no move is carried out; it is refused after being asked).</summary>
        private List<Vector3> WatchMoves()
        {
            List<Vector3> asked = new List<Vector3>();
            World.EventManager.OnSceneGroupMove += (id, pos) => { asked.Add(pos); return false; };
            return asked;
        }

        private static string Where(Case c) { return c.Id + " (" + c.Call + " " + c.Arg + ")"; }

        private void AssertDelay(Case c)
        {
            if (c.Delay >= 0.1f)
            {
                Assert.That(Delays, Has.Count.EqualTo(1), Where(c) + ": the forced delay is kept (Second Life: " + c.Delay.ToString(CultureInfo.InvariantCulture) + " s)");
                Assert.That(Delays[0], Is.InRange(100, 200));
            }
            else
            {
                Assert.That(Delays, Is.Empty, Where(c) + ": no forced delay (Second Life: " + c.Delay.ToString(CultureInfo.InvariantCulture) + " s)");
            }
        }

        [TestCaseSource(nameof(PhysicalSetterCases))]
        public void ASetterDoesNothingToAPhysicalObjectNobodyHasSelected(Case c)
        {
            SceneObjectPart part = CubeInScene(true);
            List<Vector3> asked = WatchMoves();
            part.PhysActor.Velocity = new Vector3(1.5f, 0f, 0f);
            Vector3 velocity = part.PhysActor.Velocity;
            int terse = part.TerseUpdateCounter;

            Interpreter interpreter = Run(part, Script(c.CallId));

            Assert.That(c.P0, Is.EqualTo(0f), "the measurement: no move at once");
            Assert.That(c.P3, Is.EqualTo(0f), "and none later");
            Assert.That(c.A3, Is.EqualTo(0f), "the measurement: no turn");
            Assert.That(asked, Is.Empty, Where(c) + ": the region was not asked to move it");
            Assert.That(part.ParentGroup.AbsolutePosition, Is.EqualTo(Start), Where(c) + ": position");
            Assert.That(TurnDegrees(part.ParentGroup.GroupRotation, StartRotation), Is.LessThan(0.01f), Where(c) + ": rotation");
            Assert.That(TurnDegrees(part.PhysActor.Rotation, StartRotation), Is.LessThan(0.01f), Where(c) + ": the body's rotation");
            Assert.That(part.PhysActor.Position, Is.EqualTo(Start), Where(c) + ": the body's position");
            Assert.That(part.Scale, Is.EqualTo(c.Size), Where(c) + ": size (Second Life's, after the call)");
            Assert.That(part.Scale, Is.EqualTo(CubeSize), Where(c) + ": a physical object keeps its size");
            Assert.That(part.PhysActor.Velocity, Is.EqualTo(velocity), Where(c) + ": velocity untouched");
            Assert.That(part.PhysActor.IsPhysical, Is.True, Where(c) + ": still physical");
            Assert.That(part.TerseUpdateCounter, Is.EqualTo(terse), Where(c) + ": the viewer is told nothing");
            if (c.Ret != "-")
                Assert.That((int)interpreter.ScriptState.Globals[0], Is.EqualTo(int.Parse(c.Ret, CultureInfo.InvariantCulture)), Where(c) + ": the return value");
            AssertDelay(c);
        }

        [TestCaseSource(nameof(NonPhysicalSetterCases))]
        public void ASetterActsAtOnceOnAnObjectThatIsNotPhysical(Case c)
        {
            SceneObjectPart part = CubeInScene(false);
            List<Vector3> asked = WatchMoves();

            Interpreter interpreter = Run(part, Script(c.CallId));

            if (c.P0 > 0f)
            {
                Assert.That(asked, Has.Count.EqualTo(1), Where(c) + ": the region was asked to move it");
                Assert.That(Vector3.Distance(asked[0], Start), Is.EqualTo(c.P0).Within(0.001f), Where(c) + ": by the whole step (Second Life: " + c.P0.ToString(CultureInfo.InvariantCulture) + " m)");
                Assert.That(asked[0].X - Start.X, Is.EqualTo(c.P0).Within(0.001f), Where(c) + ": along +X");
            }
            else
            {
                Assert.That(asked, Is.Empty, Where(c) + ": no move");
            }

            Assert.That(TurnDegrees(part.ParentGroup.GroupRotation, StartRotation), Is.EqualTo(c.A0).Within(0.05f), Where(c) + ": the turn (Second Life: " + c.A0.ToString(CultureInfo.InvariantCulture) + " degrees)");
            Assert.That(part.Scale, Is.EqualTo(c.Size).Using(new Vector3Comparer()), Where(c) + ": the size");
            if (c.Ret != "-")
                Assert.That((int)interpreter.ScriptState.Globals[0], Is.EqualTo(int.Parse(c.Ret, CultureInfo.InvariantCulture)), Where(c) + ": the return value");
            AssertDelay(c);
        }

        /// <summary>llMoveToTarget, llApplyImpulse and llSetTorque do nothing to an object that is not physical; llRotLookAt and llLookAt turn it at once (measured: 90 degrees for the first; the second's final pose depends on the start rotation, which the probe did not record, so which of the cube's axes llLookAt points at the target is not decided by this file: only that the turn is at once and stays).</summary>
        [TestCaseSource(nameof(NonPhysicalControlCases))]
        public void TheControlsOnAnObjectThatIsNotPhysical(Case c)
        {
            SceneObjectPart part = CubeInScene(false);
            List<Vector3> asked = WatchMoves();

            Run(part, Script(c.CallId));

            Assert.That(asked, Is.Empty, Where(c) + ": no move");
            Assert.That(c.P3, Is.EqualTo(0f));
            float turned = TurnDegrees(part.ParentGroup.GroupRotation, StartRotation);
            if (c.CallId == "rla")
                Assert.That(turned, Is.EqualTo(c.A0).Within(0.05f), Where(c) + ": at once, the whole turn");
            else if (c.CallId == "la")
            {
                Assert.That(c.A0, Is.GreaterThan(1f).And.EqualTo(c.A3), "the measurement: it turned at once and stayed");
                Assert.That(turned, Is.GreaterThan(1f), Where(c) + ": it turned at once");
            }
            else
                Assert.That(turned, Is.LessThan(0.01f), Where(c) + ": no turn");
            Assert.That(part.ParentGroup.AbsolutePosition, Is.EqualTo(Start));
        }

        // What Second Life was not asked, and Halcyon keeps: a selected physical object (being edited; kinematic), and a prim that is not the root of the object.

        [Test]
        public void ASelectedPhysicalObjectIsMovedTurnedAndResizedAsBefore()
        {
            SceneObjectPart part = CubeInScene(true);
            part.ParentGroup.IsSelected = true;
            List<Vector3> asked = WatchMoves();

            Run(part, Script("sr-z90"));
            Assert.That(TurnDegrees(part.ParentGroup.GroupRotation, StartRotation), Is.EqualTo(90f).Within(0.05f), "llSetRot");

            Run(part, Script("rp-5m"));
            Run(part, Script("pp-5m"));
            Assert.That(asked, Has.Count.EqualTo(2), "the region was asked to move it by llSetRegionPos and PRIM_POSITION");

            Run(part, Script("sz"));
            Assert.That(part.Scale, Is.EqualTo(new Vector3(0.5f, 0.5f, 1f)), "PRIM_SIZE");
        }

        [Test]
        public void AChildPrimOfAPhysicalObjectIsPlacedAndTurnedAsBefore()
        {
            SceneObjectPart root = CubeInScene(true);
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            SceneObjectPart child = new SceneObjectPart(Owner, shape, Start + new Vector3(1f, 0f, 0f), Quaternion.Identity, Vector3.Zero, false);
            child.Name = "Child";
            child.OwnerID = Owner;
            root.ParentGroup.AddPart(child);
            Vector3 offset = child.OffsetPosition;

            Run(child, "default { state_entry() { llSetPos(<0, 2, 0>); llSetLocalRot(llAxisAngle2Rot(<0, 0, 1>, PI_BY_TWO)); } }");

            Assert.That(child.OffsetPosition, Is.EqualTo(new Vector3(0f, 2f, 0f)), "the child's place");
            Assert.That(TurnDegrees(child.RotationOffset, Quaternion.Identity), Is.EqualTo(90f).Within(0.05f), "the child's turn");
            Assert.That(offset, Is.Not.EqualTo(child.OffsetPosition));
        }

        private sealed class Vector3Comparer : System.Collections.IComparer
        {
            public int Compare(object x, object y)
            {
                Vector3 a = (Vector3)x, b = (Vector3)y;
                return (Math.Abs(a.X - b.X) < 0.001f && Math.Abs(a.Y - b.Y) < 0.001f && Math.Abs(a.Z - b.Z) < 0.001f) ? 0 : 1;
            }
        }
    }
}
