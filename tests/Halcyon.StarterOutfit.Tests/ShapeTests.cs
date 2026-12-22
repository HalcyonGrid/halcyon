using System.Collections.Generic;
using System.Linq;
using Halcyon.StarterOutfit;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>The shape's height and its neutral (androgynous) build, as bounds that fail when a tweak leaves them.</summary>
    [TestFixture]
    public class ShapeTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly OutfitSettings Settings = OutfitSettings.Load(Repo.ParameterFile, Model);
        private static IReadOnlyDictionary<int, double> Shape => Settings.Parameters["shape"];

        private static double P(int id) => Shape[id];

        /// <summary>The target: "about 1.70 to 1.75 m"; the bound that fails is 1.65 to 1.80, the range of adult heights the build can be called average for.</summary>
        [Test]
        public void TheHeightIsAnAdultsAverage()
        {
            double height = Model.BodyHeight(Shape);

            Assert.That(height, Is.InRange(1.65, 1.80));
            Assert.That(height, Is.InRange(1.70, 1.75), "the design target, narrower than the bound: " + height.ToString("0.000"));
        }

        /// <summary>
        /// Androgynous: the male parameter half way (0.4 to 0.6), the female-only and male-only features at or below their middle (no breast
        /// size above 0.35 of its 0 to 1 range, no cleavage or buoyancy, no package, no pectorals), an average build rather than a lean or heavy one (body fat 0.1 to 0.35,
        /// muscles 0.3 to 0.55), and the shoulders, hips and waist neither broad nor narrow.
        /// </summary>
        [Test]
        public void TheGenderParametersAreNeutral()
        {
            Assert.That(P(80), Is.InRange(0.4, 0.6), "male");
            Assert.That(P(105), Is.InRange(0.0, 0.35), "breast size");
            Assert.That(P(507), Is.InRange(-0.2, 0.2), "breast buoyancy");
            Assert.That(P(684), Is.InRange(-0.1, 0.2), "breast cleavage");
            Assert.That(P(879), Is.InRange(0.0, 0.2), "male package");
            Assert.That(P(685), Is.InRange(-0.1, 0.3), "pectorals");
            Assert.That(P(637), Is.InRange(0.1, 0.35), "body fat");
            Assert.That(P(649), Is.InRange(0.3, 0.55), "torso muscles (female)");
            Assert.That(P(678), Is.InRange(0.3, 0.55), "torso muscles (male)");
            Assert.That(P(652), Is.InRange(0.3, 0.55), "leg muscles");
            Assert.That(P(36), Is.InRange(-0.8, 0.0), "shoulders (the default is -0.5)");
            Assert.That(P(37), Is.InRange(-0.5, 0.5), "hip width");
            Assert.That(P(676), Is.InRange(-0.2, 0.3), "love handles");
            Assert.That(P(795), Is.InRange(0.0, 0.35), "butt size (the default is 0.25)");
            Assert.That(P(157), Is.InRange(0.0, 0.2), "belly size");
        }

        [Test]
        public void TheProportionsAreAverage()
        {
            // Limbs and head are the definition's defaults or close to them: no tiny or huge head, no stilt legs, no gorilla arms.
            Assert.That(P(682), Is.InRange(0.4, 0.6), "head size");
            Assert.That(P(692), Is.InRange(-0.2, 0.2), "leg length");
            Assert.That(P(693), Is.InRange(0.4, 0.8), "arm length (the default is 0.6)");
            Assert.That(P(756), Is.InRange(-0.2, 0.2), "neck length");
            Assert.That(P(38), Is.InRange(-0.2, 0.2), "torso length");
            Assert.That(P(842), Is.InRange(-0.2, 0.2), "hip length");
            Assert.That(P(690), Is.InRange(0.4, 0.6), "eye size");
        }

        [Test]
        public void TheHeightMovesWithTheHeightParameterAndNothingElseInTheFile()
        {
            Dictionary<int, double> taller = new Dictionary<int, double>(Shape) { [33] = Shape[33] + 0.5 };
            Assert.That(Model.BodyHeight(taller) - Model.BodyHeight(Shape), Is.EqualTo(0.0601).Within(0.001));
        }
    }
}
