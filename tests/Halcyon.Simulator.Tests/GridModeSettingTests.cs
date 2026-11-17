using System;
using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Standalone mode is removed (ADR 0040): <c>[Startup] gridmode = false</c>, from the file, the environment or the command line, stops
    /// start-up with the reason; <c>true</c> or no setting at all does not. The loader exits the process on a refusal, so what is tested here
    /// is the decision (<see cref="GridModeSetting.Problem"/>) on a source built the way the loader builds it, layer by layer; the
    /// boot tests prove that the process stops (<c>SimulatorBootTests</c>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class GridModeSettingTests
    {
        private const string Variable = "HALCYON__STARTUP__GRIDMODE";

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }

        private static IConfigSource FileWith(string gridmode)
        {
            IConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            if (gridmode != null)
                startup.Set("gridmode", gridmode);
            return source;
        }

        [Test]
        public void NoSettingIsNotARefusal()
        {
            Assert.That(GridModeSetting.Problem(FileWith(null)), Is.Null);
            Assert.That(GridModeSetting.Problem(new ConfigSource()), Is.Null, "no [Startup] section");
            Assert.That(GridModeSetting.Problem(null), Is.Null);
        }

        [TestCase("true")]
        [TestCase("True")]
        [TestCase("on")]
        public void TrueIsNotARefusal(string value)
        {
            // As the loader has it: the command line's source brings the aliases (On, Off, Yes, No).
            IConfigSource source = new ConfigSource();
            source.Merge(FileWith(value));
            source.Merge(Application.CreateArgumentSource(new string[0]));

            Assert.That(GridModeSetting.Problem(source), Is.Null);
        }

        [TestCase("false")]
        [TestCase("False")]
        [TestCase("off")]
        public void FalseInTheFileIsARefusalThatNamesTheSettingAndTheDocs(string value)
        {
            // As the loader has it: the file's layer merged under the command line's source, which brings the aliases (On, Off, Yes, No).
            IConfigSource source = new ConfigSource();
            source.Merge(FileWith(value));
            source.Merge(Application.CreateArgumentSource(new string[0]));

            string problem = GridModeSetting.Problem(source);

            Assert.That(problem, Does.Contain("[Startup] gridmode = false"));
            Assert.That(problem, Does.Contain("standalone mode, which is removed (ADR 0040)"));
            Assert.That(problem, Does.Contain("docs/developing.md"));
        }

        [Test]
        public void FalseInTheEnvironmentIsARefusal()
        {
            Environment.SetEnvironmentVariable(Variable, "false");
            IConfigSource source = new ConfigSource();
            source.Merge(FileWith("true"));
            source.Merge(new EnvironmentConfigSource());

            Assert.That(GridModeSetting.Problem(source), Is.Not.Null, "the environment overrides the file");
        }

        [TestCase("--gridmode=false")]
        [TestCase("-gridmode=false")]
        [TestCase("--gridmode:false")]
        public void FalseOnTheCommandLineIsARefusalWhateverTheFileSays(string argument)
        {
            IConfigSource source = new ConfigSource();
            source.Merge(FileWith("true"));
            source.Merge(Application.CreateArgumentSource(new[] { argument }));

            Assert.That(GridModeSetting.Problem(source), Is.Not.Null);
        }

        [Test]
        public void TrueOnTheCommandLineOverridesAFalseInTheFile()
        {
            IConfigSource source = new ConfigSource();
            source.Merge(FileWith("false"));
            source.Merge(Application.CreateArgumentSource(new[] { "--gridmode=true" }));

            Assert.That(GridModeSetting.Problem(source), Is.Null, "the merged value is what counts, as for every setting");
        }

        /// <summary>
        /// A value that is present and is not true or false may have been meant as false (<c>0</c>, a typo, <c>disabled</c>, nothing at all):
        /// the simulator does not guess and start a grid region; it stops, with a message that says so and does not echo the value.
        /// </summary>
        [TestCase("0")]
        [TestCase("flase")]
        [TestCase("disabled")]
        [TestCase("sometimes")]
        [TestCase("")]
        public void AValueThatIsNotTrueOrFalseStopsStartUpWithoutEchoingIt(string value)
        {
            string problem = GridModeSetting.Problem(FileWith(value));

            Assert.That(problem, Does.Contain("[Startup] gridmode is not true or false"));
            Assert.That(problem, Does.Contain("ADR 0040"));
            Assert.That(problem, Does.Contain("docs/developing.md"));
            if (value.Length > 2)
                Assert.That(problem, Does.Not.Contain(value));
        }

        [Test]
        public void ANonBooleanValueFromTheEnvironmentOrTheCommandLineStopsStartUpToo()
        {
            Environment.SetEnvironmentVariable(Variable, "flase");
            IConfigSource fromEnvironment = new ConfigSource();
            fromEnvironment.Merge(FileWith("true"));
            fromEnvironment.Merge(new EnvironmentConfigSource());
            Assert.That(GridModeSetting.Problem(fromEnvironment), Does.Contain("is not true or false"));

            IConfigSource fromSwitch = new ConfigSource();
            fromSwitch.Merge(FileWith("true"));
            fromSwitch.Merge(Application.CreateArgumentSource(new[] { "--gridmode=0" }));
            Assert.That(GridModeSetting.Problem(fromSwitch), Does.Contain("is not true or false"));
        }
    }
}
