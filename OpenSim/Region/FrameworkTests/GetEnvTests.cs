using InWorldz.Testing;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// <c>llGetEnv</c> keys that name a grid or a product (ADR 0039, brief 46 stage B). LSL behaviour is a contract (AGENTS.md rule 6):
    /// the <c>inworldz</c> key is an old key scripts may still ask, and keeps its answer on every grid it answered "1" on; <c>halcyon</c> is the key for this product, and
    /// the grid's names default to Halcyon.
    /// </summary>
    [TestFixture]
    public class GetEnvTests
    {
        private Scene m_scene;

        private void StartScene(System.Action<Halcyon.Configuration.IConfigSource> configure)
        {
            m_scene = SceneHelper.CreateFullScene(9340, 1000, 1000, null, null, configure);
        }

        [TearDown]
        public void TearDown()
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void AGridThatSetNothingIsNamedHalcyon()
        {
            StartScene(config => config.AddConfig("GridInfo"));

            Assert.That(m_scene.GetEnv("grid_management"), Is.EqualTo("Halcyon"));
            Assert.That(m_scene.GetEnv("grid_nick"), Is.EqualTo("Halcyon"));
            Assert.That(m_scene.GetEnv("grid_name"), Is.EqualTo("Halcyon"));
        }

        [Test]
        public void TheHalcyonKeyAnswersOneOnEveryGrid()
        {
            StartScene(config => config.AddConfig("GridInfo").Set("gridmanagement", "Some Other Operator"));

            Assert.That(m_scene.GetEnv("halcyon"), Is.EqualTo("1"));
        }

        /// <summary>
        /// The old key keeps answering "1" wherever it did on a grid that set nothing (a script may gate on <c>llGetEnv("inworldz") == "1"</c>):
        /// an unset <c>gridmanagement</c> is the default grid, which used to be InWorldz and is Halcyon now.
        /// </summary>
        [Test]
        public void TheOldInWorldzKeyStillAnswersOneOnAGridThatSetNothing()
        {
            StartScene(config => config.AddConfig("GridInfo"));

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo("1"));
        }

        [TestCase("InWorldz")]
        [TestCase("Halcyon")]
        public void TheOldInWorldzKeyAnswersOneForTheLegacyAndTheDefaultGridName(string management)
        {
            StartScene(config => config.AddConfig("GridInfo").Set("gridmanagement", management));

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo("1"));
        }

        /// <summary>A grid that names itself something else was never answered "1" and still is not.</summary>
        [Test]
        public void TheOldInWorldzKeyIsEmptyForAGridManagedByAnotherName()
        {
            StartScene(config => config.AddConfig("GridInfo").Set("gridmanagement", "Some Other Operator"));

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo(string.Empty));
        }

        /// <summary>A grid with no [GridInfo] section at all must get an answer, not an exception inside a script call; it is the default grid.</summary>
        [Test]
        public void TheOldInWorldzKeyWithNoGridInfoSectionAnswersOne()
        {
            StartScene(null);

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo("1"));
        }
    }
}
