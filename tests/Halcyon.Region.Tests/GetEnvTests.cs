using Halcyon.Testing;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests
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

        /// <summary>
        /// The version rows (handoff brief 65 R1, an LSL behaviour change under AGENTS.md rule 6): <c>sim_version</c> is major.minor.patch, three fields
        /// where it had four (the fourth was the days since 2000-01-01); <c>short_version</c> and <c>long_version</c> are the same text, and carry no R-revision.
        /// </summary>
        [Test]
        public void TheVersionRowsAreThreeFieldsAndCarryNoRevision()
        {
            StartScene(config => config.AddConfig("GridInfo"));

            Assert.That(m_scene.GetEnv("sim_version"), Does.Match(@"^\d+\.\d+\.\d+$"));
            Assert.That(m_scene.GetEnv("sim_version"), Is.EqualTo(Halcyon.VersionInfo.Version));
            Assert.That(m_scene.GetEnv("short_version"), Is.EqualTo("Halcyon " + m_scene.GetEnv("sim_version")));
            Assert.That(m_scene.GetEnv("long_version"), Is.EqualTo("Halcyon " + m_scene.GetEnv("sim_version")), "no trailing R<revision>");
            Assert.That(m_scene.GetEnv("sim_channel"), Is.EqualTo("Halcyon Server"));
        }

        /// <summary>The text the viewer is told in <c>AgentMovementComplete</c> (its ChannelVersion) and the release <c>llRequestSimulatorData</c> answers are the same three-field version.</summary>
        [Test]
        public void TheSimulatorVersionTheViewerIsToldIsTheSimVersion()
        {
            StartScene(config => config.AddConfig("GridInfo"));

            Assert.That(m_scene.GetSimulatorVersion(), Is.EqualTo(m_scene.GetEnv("sim_version")));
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
