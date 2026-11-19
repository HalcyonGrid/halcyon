using System.Collections.Generic;
using System.Linq;
using Halcyon.StarterOutfit;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>
    /// The avatar definition the generator reads its ranges and its height formula from. The ranges are checked against a second source, the compiled
    /// <c>LibreMetaverse.VisualParams</c> table; the height formula against arithmetic done by hand from the skeleton file's numbers.
    /// </summary>
    [TestFixture]
    public class AvatarModelTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();

        [Test]
        public void TheShapeHasItsTweakableParametersInIdOrder()
        {
            IReadOnlyList<VisualParam> shape = Model.Tweakable("shape");

            Assert.That(shape.Select(p => p.Id), Is.Ordered);
            VisualParam height = shape.Single(p => p.Id == 33);
            Assert.That(height.Name, Is.EqualTo("Height"));
            Assert.That(height.Min, Is.EqualTo(-2.3));
            Assert.That(height.Max, Is.EqualTo(2.0));
            Assert.That(shape.Select(p => p.Id), Does.Contain(80), "the male parameter is part of the shape");
            Assert.That(shape.All(p => p.Group == 0 || p.Group == 3), Is.True, "driven parameters (group 1) are never stored in a wearable");
        }

        [Test]
        public void EveryTweakableParameterAgreesWithTheCompiledVisualParamsTable()
        {
            foreach (string wearable in new[] { "shape", "skin", "hair", "eyes", "shirt", "pants" })
            {
                foreach (VisualParam p in Model.Tweakable(wearable))
                {
                    Assert.That(LibreMetaverse.VisualParams.Params.ContainsKey(p.Id), Is.True, "parameter " + p.Id + " (" + p.Name + ") is in LibreMetaverse's table");
                    LibreMetaverse.VisualParam reference = LibreMetaverse.VisualParams.Params[p.Id];
                    Assert.That(p.Min, Is.EqualTo(reference.MinValue).Within(1e-6), p.Id + " " + p.Name + " minimum");
                    Assert.That(p.Max, Is.EqualTo(reference.MaxValue).Within(1e-6), p.Id + " " + p.Name + " maximum");
                    Assert.That(p.Default, Is.EqualTo(reference.DefaultValue).Within(1e-6), p.Id + " " + p.Name + " default");
                }
            }
        }

        [Test]
        public void TheDefaultAvatarIsAboutOnePointSevenMetres()
        {
            // All defaults: pelvis-to-foot 0.979 (hip 1.0 * -0.041, knee 0.491, ankle 0.468, foot 0.061) plus the upper body and head 0.7095 (see docs/starter-outfit.md).
            Assert.That(Model.BodyHeight(new Dictionary<int, double>()), Is.EqualTo(1.6885).Within(0.001));
        }

        [Test]
        public void OneUnitOfTheHeightSliderIsOneHundredTwentyMillimetres()
        {
            // By hand from the skeleton: Height adds 0.1 to the hip and knee bones' scale, 0.05 to the chest and torso, 0.02 to the neck:
            // 0.491*0.1 + 0.468*0.1 + 0.076*0.02 + 0.251*0.05 + 0.205*0.05 = 0.1202 m.
            double flat = Model.BodyHeight(new Dictionary<int, double>());
            double tall = Model.BodyHeight(new Dictionary<int, double> { [33] = 1 });
            Assert.That(tall - flat, Is.EqualTo(0.1202).Within(0.0005));
        }

        [Test]
        public void OneUnitOfLegLengthIsTwoTenthsOfTheLegBones()
        {
            // Leg Length adds 0.2 to the hip and knee scale: 0.2 * (0.491 + 0.468) = 0.1918 m.
            double flat = Model.BodyHeight(new Dictionary<int, double>());
            double longer = Model.BodyHeight(new Dictionary<int, double> { [692] = 1 });
            Assert.That(longer - flat, Is.EqualTo(0.1918).Within(0.0005));
        }

        [Test]
        public void MaleTakesTheMaleSkeletonThroughItsDriver()
        {
            // The male parameter drives the male skeleton parameter one to one; the full male is 85 mm taller than the full female.
            double female = Model.BodyHeight(new Dictionary<int, double> { [80] = 0 });
            double male = Model.BodyHeight(new Dictionary<int, double> { [80] = 1 });
            double half = Model.BodyHeight(new Dictionary<int, double> { [80] = 0.5 });
            Assert.That(male - female, Is.EqualTo(0.085).Within(0.002));
            Assert.That(half, Is.EqualTo((male + female) / 2).Within(0.0005), "a half-way male is half-way");
        }

        [Test]
        public void AValueOutsideTheRangeIsClampedAsTheViewerDoes()
        {
            double max = Model.BodyHeight(new Dictionary<int, double> { [33] = 2.0 });
            double beyond = Model.BodyHeight(new Dictionary<int, double> { [33] = 50 });
            Assert.That(beyond, Is.EqualTo(max));
        }

        [Test]
        public void FindAnswersNullForAnIdTheDefinitionDoesNotHave()
        {
            Assert.That(Model.Find(33).Name, Is.EqualTo("Height"));
            Assert.That(Model.Find(99999), Is.Null);
        }
    }
}
