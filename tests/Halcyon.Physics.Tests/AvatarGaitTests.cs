using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>Brief 79b stage 4 (ADR physics/0007 item 8): the hip height from the skeleton and the sliders, and the walk, run, jump and step the hip height gives.</summary>
    [TestFixture]
    public class AvatarGaitTests
    {
        private const float G = 9.8f;

        private static XDocument Character(string name)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "linden", "character", name);
            Assert.That(File.Exists(path), Is.True, name + " is copied to the test output by LibreMetaverse's content: " + path);
            return XDocument.Load(path);
        }

        private static float[] Vector(string text)
        {
            return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        }

        private static byte[] Sliders(byte height, byte legs)
        {
            byte[] vp = new byte[AvatarAppearance.VISUALPARAM_COUNT];
            for (int i = 0; i < vp.Length; i++) vp[i] = 128;
            vp[AvatarBody.BodyHeight] = height;
            vp[AvatarBody.LegLength] = legs;
            return vp;
        }

        /// <summary>
        /// The hip height rebuilt from the viewer's own files: the hip joint's height above the sole is the foot, the shin and the thigh of avatar_skeleton.xml (0.061, 0.468 and 0.491 m),
        /// the two long bones scaled by the Height (id 33) and Leg Length (id 692) parameters of avatar_lad.xml (0.1 and 0.2 of their length per unit over -2.3 to 2 and -1 to 1). It fails
        /// when the table's numbers or the formula differ from what the files say.
        /// </summary>
        [TestCase((byte)0, (byte)0)]
        [TestCase((byte)255, (byte)255)]
        [TestCase((byte)128, (byte)128)]
        [TestCase((byte)30, (byte)220)]
        [TestCase((byte)200, (byte)10)]
        public void TheHipHeightIsWhatTheSkeletonAndTheSlidersSay(byte height, byte legs)
        {
            XDocument skeleton = Character("avatar_skeleton.xml");
            float Offset(string bone) { return Math.Abs(Vector((string)skeleton.Descendants("bone").First(b => (string)b.Attribute("name") == bone).Attribute("pos"))[2]); }
            float knee = Offset("mKneeRight"), ankle = Offset("mAnkleRight"), sole = Offset("mFootRight");
            Assert.That(knee, Is.EqualTo(0.491f), "thigh");
            Assert.That(ankle, Is.EqualTo(0.468f), "shin");
            Assert.That(sole, Is.EqualTo(0.061f), "ankle to sole");

            XDocument lad = Character("avatar_lad.xml");
            float scale = 1f;
            foreach ((int id, int position, byte b) in new[] { (33, AvatarBody.BodyHeight, height), (692, AvatarBody.LegLength, legs) })
            {
                XElement param = lad.Descendants("param").First(p => (string)p.Attribute("id") == id.ToString());
                float min = (float)param.Attribute("value_min"), max = (float)param.Attribute("value_max");
                foreach (string bone in new[] { "mHipRight", "mKneeRight" })
                {
                    Assert.That(Vector((string)param.Descendants("bone").First(x => (string)x.Attribute("name") == bone).Attribute("scale"))[2], Is.EqualTo(id == 33 ? 0.1f : 0.2f), "id " + id + " scales " + bone);
                }

                Assert.That(position, Is.EqualTo(AvatarBody.Parameters.First(p => p.Id == id).Position), "the table's position of id " + id);
                scale += (id == 33 ? 0.1f : 0.2f) * (min + b / 255f * (max - min));
            }

            float expected = sole + (knee + ankle) * scale;
            Assert.That(AvatarBody.HipHeight(Sliders(height, legs)), Is.EqualTo(expected).Within(1e-4f));
        }

        [Test]
        public void TheHipHeightRunsFromSixtyOneCentimetresToAMetreForty()
        {
            Assert.That(AvatarBody.HipHeight(Sliders(0, 0)), Is.EqualTo(0.61f).Within(0.01f), "minimum: 0.6076 less the middle sliders' share");
            Assert.That(AvatarBody.HipHeight(Sliders(255, 255)), Is.EqualTo(1.40f).Within(0.01f));
            Assert.That(AvatarBody.HipHeight(Sliders(127, 127)), Is.EqualTo(1.006f).Within(0.004f), "the middle: inside the realistic 0.7 to 1.1");
        }

        /// <summary>The leg-length term of the hip height is SetHeight's own leg term (0.3836), which checks the derivation.</summary>
        [Test]
        public void TheLegTermIsTheOneTheSimulatorsHeightUses()
        {
            float a = AvatarBody.HipHeight(Sliders(128, 0)), b = AvatarBody.HipHeight(Sliders(128, 255));
            Assert.That(b - a, Is.EqualTo(0.3836f).Within(1e-4f));
        }

        /// <summary>The walk is the Froude relation's sqrt(0.25 g L), the run twice it, flying a constant of its own (15.36 m/s): the table of ADR physics/0007 item 8.</summary>
        [TestCase((byte)0, (byte)0, 1.22f, 2.44f)]
        [TestCase((byte)127, (byte)127, 1.57f, 3.14f)]
        [TestCase((byte)255, (byte)255, 1.85f, 3.69f)]
        public void TheWalkAndTheRunAreFromTheLegs(byte height, byte legs, float walk, float run)
        {
            float l = AvatarBody.HipHeight(Sliders(height, legs));
            Assert.That(AvatarBody.WalkSpeed(l, G), Is.EqualTo(walk).Within(0.02f));
            Assert.That(AvatarBody.RunSpeed(l, G), Is.EqualTo(run).Within(0.04f));
            Assert.That(AvatarBody.RunSpeed(l, G), Is.EqualTo(2f * AvatarBody.WalkSpeed(l, G)));
        }

        [Test]
        public void FlyingIsTodaysFifteenPointThreeSixWhateverTheLegs()
        {
            Assert.That(AvatarBody.FlySpeed, Is.EqualTo(0.03f * 128f * 4f));
        }

        /// <summary>A jump leaves the ground at sqrt(2 g x 0.5 L): a jump of half the hip height, 0.50 m at the middle (0.30 to 0.70 over the range); the step-up is 0.33 L.</summary>
        [Test]
        public void TheJumpIsHalfTheHipHeightAndTheStepAThirdOfIt()
        {
            float mid = AvatarBody.HipHeight(Sliders(127, 127));
            float v = AvatarBody.JumpSpeed(mid, G);
            Assert.That(v, Is.EqualTo(3.14f).Within(0.02f));
            Assert.That(v * v / (2f * G), Is.EqualTo(0.5f * mid).Within(1e-4f));
            Assert.That(v * v / (2f * G), Is.EqualTo(0.50f).Within(0.01f));
            Assert.That(AvatarBody.StepUp(mid), Is.EqualTo(0.33f).Within(0.005f));
            Assert.That(AvatarBody.JumpSpeed(AvatarBody.HipHeight(Sliders(0, 0)), G) * AvatarBody.JumpSpeed(AvatarBody.HipHeight(Sliders(0, 0)), G) / (2f * G), Is.EqualTo(0.30f).Within(0.01f));
            Assert.That(AvatarBody.StepUp(AvatarBody.HipHeight(Sliders(0, 0))), Is.EqualTo(0.20f).Within(0.01f));
            Assert.That(AvatarBody.StepUp(AvatarBody.HipHeight(Sliders(255, 255))), Is.EqualTo(0.46f).Within(0.01f));
        }

        /// <summary>The four shapes of ADR physics/0009's context table: every slider at its minimum, the default appearance, every slider at the middle, every slider at its maximum.</summary>
        private static byte[] Shape(string shape)
        {
            switch (shape)
            {
                case "minimum": return Sliders(0, 0);
                case "default": return AvatarAppearance.GetDefaultVisualParams();
                case "middle": return Sliders(128, 128);
                default: return Sliders(255, 255);
            }
        }

        /// <summary>
        /// ADR physics/0009 section 2 and its table: the climb starts above what the avatar walks up (0.33 L + r (1 - cos 65 degrees), r = 0.2 m: 0.115 m), reaches 1.2 L (never above the cap of
        /// 1.7 m, which no slider shape reaches) and moves at the walk's speed.
        /// </summary>
        [TestCase("minimum", 0.608f, 0.316f, 0.73f, 1.22f)]
        [TestCase("default", 0.920f, 0.419f, 1.10f, 1.50f)]
        [TestCase("middle", 1.006f, 0.447f, 1.21f, 1.57f)]
        [TestCase("maximum", 1.404f, 0.578f, 1.68f, 1.85f)]
        public void TheClimbsNumbersForTheFourShapesAreTheDocumentedOnes(string shape, float hip, float minimum, float reach, float speed)
        {
            float l = AvatarBody.HipHeight(Shape(shape));
            Assert.That(l, Is.EqualTo(hip).Within(0.004f), shape + " hip height");
            Assert.That(AvatarBody.ClimbMinimum(l, 0.2f), Is.EqualTo(minimum).Within(0.004f), shape + ": the highest edge walked up (0.33 L + 0.115)");
            Assert.That(AvatarBody.ClimbMinimum(l, 0.2f), Is.EqualTo(AvatarBody.StepUp(l) + 0.2f * (1f - (float)Math.Cos(65.0 * Math.PI / 180.0))).Within(1e-5f));
            Assert.That(AvatarBody.ClimbReach(l), Is.EqualTo(reach).Within(0.006f), shape + ": 1.2 L");
            Assert.That(AvatarBody.ClimbReach(l), Is.EqualTo(1.2f * l).Within(1e-5f), shape + ": the cap binds for no slider shape");
            Assert.That(AvatarBody.ClimbSpeed(l, G), Is.EqualTo(speed).Within(0.01f), shape + ": the walk's speed");
            Assert.That(AvatarBody.ClimbSpeed(l, G), Is.EqualTo(AvatarBody.WalkSpeed(l, G)));
            Assert.That(AvatarBody.ClimbReach(l), Is.GreaterThan(AvatarBody.ClimbMinimum(l, 0.2f)), "there is a band to climb in");
        }

        /// <summary>The cap of 1.7 m (1.2 times the largest hip height the sliders give, rounded up) is a guard: a body that is taller than the sliders make is held to it.</summary>
        [Test]
        public void TheClimbReachIsHeldToTheCap()
        {
            Assert.That(AvatarBody.ClimbReachCap, Is.EqualTo(1.7f));
            Assert.That(AvatarBody.ClimbReach(1.5f), Is.EqualTo(1.7f), "1.2 x 1.5 is 1.8");
            Assert.That(AvatarBody.ClimbReach(1.4f), Is.EqualTo(1.68f).Within(1e-5f), "just under it: not held");
            Assert.That(AvatarBody.ClimbReach(AvatarBody.HipHeight(Sliders(255, 255))), Is.LessThan(AvatarBody.ClimbReachCap), "no slider shape reaches it");
        }

        [Test]
        public void TheDefaultAppearancesHipHeightIsTheDefaultSlidersAndAMessageTooShortReadsDefaults()
        {
            Assert.That(AvatarBody.HipHeight(null), Is.EqualTo(AvatarBody.HipHeight(AvatarAppearance.GetDefaultVisualParams())));
            Assert.That(new AvatarAppearance().HipHeight, Is.EqualTo(AvatarBody.HipHeight(AvatarAppearance.GetDefaultVisualParams())));
        }
    }
}
