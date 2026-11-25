using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>Brief 79b stage 1 (ADR physics/0007 item 7): the avatar's mass from the sliders, the parameter map, and the table of example shapes.</summary>
    [TestFixture]
    public class AvatarBodyTests
    {
        private static string CharacterFile(string name)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "linden", "character", name);
            Assert.That(File.Exists(path), Is.True, name + " is copied to the test output by LibreMetaverse's content: " + path);
            return path;
        }

        /// <summary>The parameters of the appearance message, rebuilt the way the message is made: groups 0 and 3 of avatar_lad.xml, in the order of their distinct ids.</summary>
        private static List<XElement> MessageParameters()
        {
            XDocument lad = XDocument.Load(CharacterFile("avatar_lad.xml"));
            return lad.Descendants("param")
                .Where(p => p.Attribute("id") != null && ((string)p.Attribute("group") is "0" or "3"))
                .GroupBy(p => (int)p.Attribute("id"))
                .OrderBy(g => g.Key)
                .Select(g => g.First())
                .ToList();
        }

        [Test]
        public void TheMessageHasAsManyParametersAsTheSimulatorKeeps()
        {
            Assert.That(MessageParameters().Count, Is.EqualTo(AvatarAppearance.VISUALPARAM_COUNT));
        }

        /// <summary>The table of the parameters this record reads, in code, rebuilt from avatar_lad.xml: it fails when a position or an id differs.</summary>
        [Test]
        public void TheParameterTableIsWhatAvatarLadSaysItIs()
        {
            List<XElement> message = MessageParameters();
            foreach (AvatarBody.Parameter p in AvatarBody.Parameters)
            {
                XElement e = message[p.Position];
                Assert.That((int)e.Attribute("id"), Is.EqualTo(p.Id), "position " + p.Position + " is id " + p.Id + " (" + p.Name + ")");
                Assert.That(((string)e.Attribute("name")).Replace('_', ' ').ToLowerInvariant(), Is.EqualTo(p.Name.ToLowerInvariant()), "id " + p.Id + " is " + p.Name);
                // p runs from the minimum to the maximum: the formulas read a slider as 0 to 1 and the ranges they assume are the file's
                double min = (double)e.Attribute("value_min"), max = (double)e.Attribute("value_max");
                Assert.That(max, Is.GreaterThan(min), p.Name);
            }

            Assert.That(AvatarBody.Parameters.Select(p => p.Position).Distinct().Count(), Is.EqualTo(AvatarBody.Parameters.Count), "no position twice");
        }

        /// <summary>The sliders that are 0 to 1 in the file, as the index formulas assume; the height and the thickness and the leg length have their own ranges, which the formulas' constants already hold.</summary>
        [Test]
        public void TheSlidersTheIndexReadsRunFromZeroToOne()
        {
            List<XElement> message = MessageParameters();
            foreach (int position in new[] { AvatarBody.Male, AvatarBody.BodyFat, AvatarBody.TorsoMusclesFemale, AvatarBody.TorsoMusclesMale, AvatarBody.LegMuscles, AvatarBody.HeadSize })
            {
                Assert.That((double)message[position].Attribute("value_min"), Is.EqualTo(0.0), "position " + position);
                Assert.That((double)message[position].Attribute("value_max"), Is.EqualTo(1.0), "position " + position);
            }
        }

        /// <summary>The height formula is SetHeight's less the shoes: with the shoe sliders at zero the two agree for any sliders, so the stored number and this one cannot disagree.</summary>
        [Test]
        public void TheHeightWithoutShoesAgreesWithTheSimulatorsOwnHeightWhereThereAreNoShoes()
        {
            Random random = new Random(79);
            for (int i = 0; i < 50; i++)
            {
                byte[] vp = new byte[AvatarAppearance.VISUALPARAM_COUNT];
                random.NextBytes(vp);
                vp[AvatarBody.HeelHeight] = 0;
                vp[AvatarBody.PlatformHeight] = 0;
                AvatarAppearance appearance = new AvatarAppearance(LibreMetaverse.UUID.Zero, null, null, vp);
                Assert.That(AvatarBody.HeightWithoutShoes(vp), Is.EqualTo(appearance.AvatarHeight).Within(1e-4f));
            }
        }

        private static byte[] Sliders(byte all)
        {
            byte[] vp = new byte[AvatarAppearance.VISUALPARAM_COUNT];
            for (int i = 0; i < vp.Length; i++) vp[i] = all;
            return vp;
        }

        /// <summary>The table of ADR physics/0007 item 7: every slider at its minimum, the middle and its maximum.</summary>
        [TestCase((byte)0, 1.231f, 15f, 22.7f)]
        [TestCase((byte)255, 2.280f, 32f, 166.3f)]
        public void TheExtremeShapesHaveTheDocumentedMass(byte slider, float height, float bmi, float mass)
        {
            byte[] vp = Sliders(slider);
            Assert.That(AvatarBody.HeightWithoutShoes(vp), Is.EqualTo(height).Within(0.001f));
            Assert.That(AvatarBody.BodyMassIndex(vp), Is.EqualTo(bmi).Within(0.001f));
            Assert.That(AvatarBody.Mass(vp), Is.EqualTo(mass).Within(0.06f));
        }

        [Test]
        public void TheMiddleShapeIs67Point8Kilograms()
        {
            // The middle of a byte is 127.5: the two bytes either side bracket the table's 1.755 m, 22 and 67.8 kg.
            foreach (byte b in new byte[] { 127, 128 })
            {
                byte[] vp = Sliders(b);
                Assert.That(AvatarBody.HeightWithoutShoes(vp), Is.EqualTo(1.755f).Within(0.003f));
                Assert.That(AvatarBody.BodyMassIndex(vp), Is.EqualTo(22f).Within(0.05f));
                Assert.That(AvatarBody.Mass(vp), Is.EqualTo(67.8f).Within(0.3f));
            }
        }

        /// <summary>The owner's four shapes of the Second Life fixture (heights as Second Life's llGetAgentSize gave them, shoes included) and the tallest other avatar, at the middle index.</summary>
        [TestCase(1.412f, 43.9f)]
        [TestCase(1.591f, 55.7f)]
        [TestCase(1.671f, 61.4f)]
        [TestCase(1.929f, 81.9f)]
        [TestCase(2.227f, 109.1f)]
        public void TheSecondLifeShapesAtTheMiddleIndexHaveTheDocumentedMass(float height, float mass)
        {
            Assert.That(AvatarBody.MassOf(height, 22f), Is.EqualTo(mass).Within(0.06f));
        }

        [Test]
        public void TheIndexIsHeldToItsLimits()
        {
            // Every slider at the minimum is 12 and held to 15; the maximum is 32, inside the upper limit.
            Assert.That(AvatarBody.BodyMassIndex(Sliders(0)), Is.EqualTo(15f));
            byte[] heavy = Sliders(255);
            Assert.That(AvatarBody.BodyMassIndex(heavy), Is.LessThanOrEqualTo(40f));
        }

        [Test]
        public void BodyFatMovesTheIndexMostThenThicknessThenMuscle()
        {
            byte[] baseline = Sliders(128);
            float at = AvatarBody.BodyMassIndex(baseline);
            float Delta(int position)
            {
                byte[] vp = (byte[])baseline.Clone();
                vp[position] = 255;
                return AvatarBody.BodyMassIndex(vp) - at;
            }

            float fat = Delta(AvatarBody.BodyFat), thickness = Delta(AvatarBody.BodyThickness), legs = Delta(AvatarBody.LegMuscles);
            Assert.That(fat, Is.EqualTo(6f).Within(0.05f), "12 x half a slider");
            Assert.That(thickness, Is.EqualTo(2.5f).Within(0.05f), "5 x half a slider");
            Assert.That(legs, Is.EqualTo(0.75f).Within(0.05f), "3 x half of the mean of two sliders");
            Assert.That(fat, Is.GreaterThan(thickness));
            Assert.That(thickness, Is.GreaterThan(legs));
        }

        [Test]
        public void TheTorsoMusclesThatCountAreTheSexes()
        {
            byte[] female = Sliders(128);
            female[AvatarBody.Male] = 0;
            byte[] male = (byte[])female.Clone();
            male[AvatarBody.Male] = 255;
            float femaleBase = AvatarBody.BodyMassIndex(female), maleBase = AvatarBody.BodyMassIndex(male);

            female[AvatarBody.TorsoMusclesMale] = 255;     // a male's slider on a female body: nothing
            Assert.That(AvatarBody.BodyMassIndex(female), Is.EqualTo(femaleBase));
            female[AvatarBody.TorsoMusclesFemale] = 255;
            Assert.That(AvatarBody.BodyMassIndex(female), Is.GreaterThan(femaleBase));

            male[AvatarBody.TorsoMusclesFemale] = 255;
            Assert.That(AvatarBody.BodyMassIndex(male), Is.EqualTo(maleBase));
            male[AvatarBody.TorsoMusclesMale] = 255;
            Assert.That(AvatarBody.BodyMassIndex(male), Is.GreaterThan(maleBase));
        }

        [Test]
        public void ShoesAndAttachmentsAddNothing()
        {
            byte[] bare = Sliders(100);
            byte[] shod = (byte[])bare.Clone();
            shod[AvatarBody.HeelHeight] = 255;
            shod[AvatarBody.PlatformHeight] = 255;
            Assert.That(AvatarBody.Mass(shod), Is.EqualTo(AvatarBody.Mass(bare)), "the height without shoes");

            AvatarAppearance appearance = new AvatarAppearance(LibreMetaverse.UUID.Zero, null, null, bare);
            float before = appearance.Mass;
            appearance.SetAttachment(1, true, LibreMetaverse.UUID.Random(), LibreMetaverse.UUID.Random());
            Assert.That(appearance.Mass, Is.EqualTo(before));
        }

        /// <summary>The stored height number is never read: set it to nonsense and the mass is the sliders'.</summary>
        [Test]
        public void TheStoredHeightNumberIsNotWhatTheMassComesFrom()
        {
            AvatarAppearance appearance = new AvatarAppearance(LibreMetaverse.UUID.Zero, null, null, Sliders(128));
            float mass = appearance.Mass;
            appearance.AvatarHeight = 9f;
            Assert.That(appearance.Mass, Is.EqualTo(mass));
            Assert.That(appearance.Mass, Is.EqualTo(AvatarBody.Mass(Sliders(128))));
        }

        [Test]
        public void TheDefaultAppearanceHasTheMassOfItsDefaultSliders()
        {
            AvatarAppearance appearance = new AvatarAppearance();
            Assert.That(appearance.Mass, Is.EqualTo(AvatarBody.DefaultMass));
            Assert.That(AvatarBody.DefaultMass, Is.EqualTo(AvatarBody.Mass(Sliders(AvatarAppearance.VISUALPARAM_DEFAULT))));
            Assert.That(AvatarBody.DefaultMass, Is.InRange(40f, 90f));
        }

        [Test]
        public void ASliderChangedInASessionChangesTheMass()
        {
            AvatarAppearance appearance = new AvatarAppearance();
            float before = appearance.Mass;
            byte[] fatter = (byte[])appearance.VisualParams.Clone();
            fatter[AvatarBody.BodyFat] = 255;
            appearance.SetVisualParams(fatter);
            Assert.That(appearance.Mass, Is.GreaterThan(before));
            Assert.That(appearance.Mass, Is.EqualTo(AvatarBody.Mass(fatter)));
        }

        [Test]
        public void AMessageTooShortToHaveASliderReadsItsDefault()
        {
            Assert.That(AvatarBody.Mass(null), Is.EqualTo(AvatarBody.DefaultMass));
            Assert.That(AvatarBody.Mass(new byte[10]), Is.EqualTo(AvatarBody.Mass(new byte[10].Concat(Enumerable.Repeat(AvatarAppearance.VISUALPARAM_DEFAULT, 243)).ToArray())));
        }
    }
}
