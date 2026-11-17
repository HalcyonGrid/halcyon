using InWorldz.Testing;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// <c>llGetEnv</c> keys that name a grid or a product (ADR 0039, brief 46 stage B). LSL behaviour is a contract (AGENTS.md rule 6):
    /// the <c>inworldz</c> key is an old key scripts may still ask, and keeps its answer; <c>halcyon</c> is the key for this product, and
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

        /// <summary>The old key keeps answering what it answered: "1" only where the grid's own setting says InWorldz, so on a default grid it is empty.</summary>
        [Test]
        public void TheOldInWorldzKeyIsEmptyOnAGridThatSetNothing()
        {
            StartScene(config => config.AddConfig("GridInfo"));

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo(string.Empty));
        }

        [Test]
        public void TheOldInWorldzKeyAnswersOneWhereTheGridsManagementSaysSo()
        {
            StartScene(config => config.AddConfig("GridInfo").Set("gridmanagement", "InWorldz"));

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo("1"));
        }

        /// <summary>A grid with no [GridInfo] section at all must get an answer, not an exception inside a script call.</summary>
        [Test]
        public void TheOldInWorldzKeyWithNoGridInfoSectionIsEmpty()
        {
            StartScene(null);

            Assert.That(m_scene.GetEnv("inworldz"), Is.EqualTo(string.Empty));
        }
    }
}
