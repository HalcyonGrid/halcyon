using System;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.FrameworkTests;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// llGetMinScaleFactor, llGetMaxScaleFactor and llScaleByFactor (HalcyonGrid/phlox#6, brief 23 item 2). The limits are
    /// Halcyon's own: SceneObjectPart.MIN_PART_SCALE and the scene's non-physical prim maximum (m_maxNonphys), not Second Life's.
    /// </summary>
    [TestFixture]
    public class ScaleByFactorTests
    {
        private const float Min = SceneObjectPart.MIN_PART_SCALE;

        private Scene world;
        private MockScriptEngine engine;

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(9201, 1000, 1000);
            world.m_maxNonphys = 64f;      // set explicitly: the tests do not depend on the default
            engine = new MockScriptEngine(world, configSource);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private SceneObjectPart Part(string name, uint localId, Vector3 size, Vector3 offset)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, localId);
            part.Scale = size;
            part.OffsetPosition = offset;
            return part;
        }

        /// <summary>Three cubes: the root 1 m, a child 2 m at (3,0,0), a child 0.5 m at (0,4,1). Returns the API of the root.</summary>
        private LSLSystemAPI Linkset(out SceneObjectPart root, out SceneObjectPart childA, out SceneObjectPart childB)
        {
            root = Part("root", 1, new Vector3(1, 1, 1), Vector3.Zero);
            childA = Part("a", 2, new Vector3(2, 2, 2), new Vector3(3, 0, 0));
            childB = Part("b", 3, new Vector3(0.5f, 0.5f, 0.5f), new Vector3(0, 4, 1));
            var group = new SceneObjectGroup(root);
            group.AddPart(childA);
            group.AddPart(childB);
            return new LSLSystemAPI(engine, root, 0, UUID.Zero);
        }

        [Test]
        public void TheFactorsAreBoundedByTheSmallestAndTheLargestPart()
        {
            var api = Linkset(out _, out _, out _);

            // the largest part is 2 m: 64 / 2 = 32. The smallest is 0.5 m: Min / 0.5.
            Assert.That(api.llGetMaxScaleFactor(), Is.EqualTo(32f).Within(1e-5));
            Assert.That(api.llGetMinScaleFactor(), Is.EqualTo(Min / 0.5f).Within(1e-9));
        }

        [Test]
        public void TheFactorsFollowTheRegionsConfiguredMaximum()
        {
            var api = Linkset(out _, out _, out _);
            world.m_maxNonphys = 10f;

            Assert.That(api.llGetMaxScaleFactor(), Is.EqualTo(5f).Within(1e-5));
        }

        [Test]
        public void OneIsAlwaysWithinTheLimits()
        {
            var api = Linkset(out _, out _, out _);

            Assert.That(api.llGetMinScaleFactor(), Is.LessThanOrEqualTo(1f));
            Assert.That(api.llGetMaxScaleFactor(), Is.GreaterThanOrEqualTo(1f));
        }

        [Test]
        public void ScalingScalesEverySizeAndEveryOffsetFromTheRootAndNotTheRoot()
        {
            var api = Linkset(out var root, out var a, out var b);
            root.GroupPosition = new Vector3(100, 100, 30);

            Assert.That(api.llScaleByFactor(3f), Is.EqualTo(1));

            Assert.That(root.Scale, Is.EqualTo(new Vector3(3, 3, 3)));
            Assert.That(a.Scale, Is.EqualTo(new Vector3(6, 6, 6)));
            Assert.That(b.Scale, Is.EqualTo(new Vector3(1.5f, 1.5f, 1.5f)));
            Assert.That(a.OffsetPosition, Is.EqualTo(new Vector3(9, 0, 0)));
            Assert.That(b.OffsetPosition, Is.EqualTo(new Vector3(0, 12, 3)));
            Assert.That(root.GroupPosition, Is.EqualTo(new Vector3(100, 100, 30)), "the root stays where it is");
        }

        [Test]
        public void AFactorOfOneSucceedsAndChangesNothing()
        {
            var api = Linkset(out var root, out var a, out _);

            Assert.That(api.llScaleByFactor(1f), Is.EqualTo(1));
            Assert.That(root.Scale, Is.EqualTo(new Vector3(1, 1, 1)));
            Assert.That(a.OffsetPosition, Is.EqualTo(new Vector3(3, 0, 0)));
        }

        [Test]
        public void ScalingDownAndBackRestoresTheLinkset()
        {
            var api = Linkset(out var root, out var a, out var b);

            Assert.That(api.llScaleByFactor(0.25f), Is.EqualTo(1));
            Assert.That(api.llScaleByFactor(4f), Is.EqualTo(1));

            Assert.That(root.Scale.X, Is.EqualTo(1f).Within(1e-5));
            Assert.That(a.Scale.X, Is.EqualTo(2f).Within(1e-5));
            Assert.That(b.OffsetPosition.Y, Is.EqualTo(4f).Within(1e-5));
        }

        [Test]
        public void TheLimitsThemselvesAreAccepted()
        {
            var api = Linkset(out _, out var a, out _);

            Assert.That(api.llScaleByFactor(api.llGetMaxScaleFactor()), Is.EqualTo(1));
            Assert.That(a.Scale.X, Is.LessThanOrEqualTo(64f), "rounding never takes a part past the limit");
        }

        [Test]
        public void PastTheLimitReturnsFalseAndChangesNothing()
        {
            var api = Linkset(out var root, out var a, out var b);
            float max = api.llGetMaxScaleFactor();
            float min = api.llGetMinScaleFactor();

            Assert.That(api.llScaleByFactor(max * 1.001f), Is.EqualTo(0));
            Assert.That(api.llScaleByFactor(min * 0.999f), Is.EqualTo(0));

            Assert.That(root.Scale, Is.EqualTo(new Vector3(1, 1, 1)));
            Assert.That(a.Scale, Is.EqualTo(new Vector3(2, 2, 2)));
            Assert.That(b.Scale, Is.EqualTo(new Vector3(0.5f, 0.5f, 0.5f)));
            Assert.That(a.OffsetPosition, Is.EqualTo(new Vector3(3, 0, 0)));
            Assert.That(b.OffsetPosition, Is.EqualTo(new Vector3(0, 4, 1)));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ZeroNegativeAndNonNumbersReturnFalse(float factor)
        {
            var api = Linkset(out var root, out _, out _);

            Assert.That(api.llScaleByFactor(factor), Is.EqualTo(0));
            Assert.That(root.Scale, Is.EqualTo(new Vector3(1, 1, 1)));
        }

        [Test]
        public void ASinglePartFarOverTheLimitStopsTheWholeLinksetNotJustItself()
        {
            var api = Linkset(out var root, out var a, out _);

            // 40 would take the 2 m part to 80 m, past 64, though the 1 m root (40 m) and the small one (20 m) would be fine
            Assert.That(api.llScaleByFactor(40f), Is.EqualTo(0));
            Assert.That(root.Scale, Is.EqualTo(new Vector3(1, 1, 1)));
            Assert.That(a.Scale, Is.EqualTo(new Vector3(2, 2, 2)));
        }

        [Test]
        public void TheLongestDimensionDecidesNotTheFirst()
        {
            var root = Part("root", 1, new Vector3(1, 1, 8), Vector3.Zero);
            new SceneObjectGroup(root);
            var api = new LSLSystemAPI(engine, root, 0, UUID.Zero);

            Assert.That(api.llGetMaxScaleFactor(), Is.EqualTo(8f).Within(1e-5));
            Assert.That(api.llGetMinScaleFactor(), Is.EqualTo(Min).Within(1e-9));
        }

        [Test]
        public void ASinglePrimLinksetWorks()
        {
            var root = Part("root", 1, new Vector3(0.5f, 0.5f, 0.5f), Vector3.Zero);
            new SceneObjectGroup(root);
            var api = new LSLSystemAPI(engine, root, 0, UUID.Zero);

            Assert.That(api.llScaleByFactor(2f), Is.EqualTo(1));
            Assert.That(root.Scale, Is.EqualTo(new Vector3(1, 1, 1)));
        }

        // Compile tests: the three names compile with the signatures the LSL wiki gives.
        [Test]
        public void TheFunctionsCompileWithTheirSignatures()
        {
            string source = "default { state_entry() { float lo = llGetMinScaleFactor(); float hi = llGetMaxScaleFactor(); integer ok = llScaleByFactor(lo + (hi - lo) / 2.0); } }";
            var errors = new System.Collections.Generic.List<string>();
            var listener = new CollectingListener(errors);
            Assert.That(new MCompilerFrontend(listener).Compile(source), Is.Not.Null, string.Join("; ", errors));

            string wrong = "default { state_entry() { string s = llGetMaxScaleFactor(); } }";
            errors.Clear();
            Assert.That(new MCompilerFrontend(listener).Compile(wrong), Is.Null, "a float is not a string");
        }

        private sealed class CollectingListener : ILSLListener
        {
            private readonly System.Collections.Generic.List<string> errors;
            public CollectingListener(System.Collections.Generic.List<string> errors) { this.errors = errors; }
            public void Info(string message) { }
            public void Error(string message) { errors.Add(message); }
            public bool HasErrors() { return errors.Count > 0; }
            public void CompilationFinished() { }
        }
    }
}
