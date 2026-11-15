using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// The command line as configuration (ArgvConfigSource.AddSwitch): the spellings it accepts, which are
    /// the ones operators' launch scripts use (docs/compatibility.md, tests/Halcyon.Simulator.Tests/LaunchLineTests.cs).
    /// </summary>
    public class ArgumentSwitchCharacterization : EngineTestBase
    {
        public ArgumentSwitchCharacterization(IConfigEngine engine) : base(engine) { }

        private IConfigSection Startup(params string[] args)
        {
            IConfigDoc doc = Engine.FromArguments(args,
                ("Startup", "inifile", null), ("Startup", "inimaster", null), ("Startup", "gui", null), ("Startup", "gridmode", "g"));
            return doc.Section("Startup");
        }

        [TestCase("--inifile=a.ini")]
        [TestCase("-inifile=a.ini")]
        [TestCase("/inifile=a.ini")]
        [TestCase("--inifile:a.ini")]
        public void NameEqualsValueForms(string arg)
        {
            Assert.That(Startup(arg).Get("inifile"), Is.EqualTo("a.ini"));
        }

        [TestCase("--inifile")]
        [TestCase("-inifile")]
        [TestCase("/inifile")]
        public void ValueInTheNextArgumentForms(string name)
        {
            Assert.That(Startup(name, "a.ini").Get("inifile"), Is.EqualTo("a.ini"));
        }

        [Test]
        public void QuotesAroundTheValueAreStripped()
        {
            Assert.That(Startup("--inifile=\"my file.ini\"").Get("inifile"), Is.EqualTo("my file.ini"));
            Assert.That(Startup("-inifile", "'x.ini'").Get("inifile"), Is.EqualTo("x.ini"));
        }

        [Test]
        public void ASwitchWithNoValueIsPresentWithAnEmptyString()
        {
            IConfigSection s = Startup("-gui");
            Assert.That(s.Contains("gui"), Is.True);
            Assert.That(s.Get("gui"), Is.EqualTo(""));
        }

        [Test]
        public void SwitchNamesAreCaseInsensitiveButTheKeyTakesTheRegisteredSpelling()
        {
            IConfigSection s = Startup("-INIFILE=a.ini");
            Assert.That(s.Get("inifile"), Is.EqualTo("a.ini"));
        }

        [Test]
        public void ShortNameIsUsedWhenTheLongNameIsAbsent()
        {
            Assert.That(Startup("-g", "true").Get("gridmode"), Is.EqualTo("true"));
            Assert.That(Startup("--gridmode=false").Get("gridmode"), Is.EqualTo("false"));
        }

        [Test]
        public void ASwitchThatIsNotOnTheCommandLineIsAbsent()
        {
            IConfigSection s = Startup("--inifile=a.ini");
            Assert.That(s.Contains("inimaster"), Is.False);
        }

        [Test]
        public void ASwitchNotRegisteredIsIgnored()
        {
            IConfigSection s = Startup("--unknown=1", "--inifile=a.ini");
            Assert.That(s.Contains("unknown"), Is.False);
            Assert.That(s.Keys, Is.EqualTo(new[] { "inifile" }));
        }

        [Test]
        public void TheSectionExistsOnceASwitchIsRegisteredEvenWithNoArguments()
        {
            Assert.That(Startup().Keys, Is.Empty);
        }

        [Test]
        public void TheSameSwitchTwiceIsAnError()
        {
            Assert.That(Outcome(() => Startup("--inifile=a", "--inifile=b")), Is.EqualTo("throws ArgumentException"));
        }

        [Test]
        public void ArgumentsLayerOverAFileByMerge()
        {
            IConfigDoc file = Ini("[Startup]\ninifile = Halcyon.ini\ngridmode = false\n");
            IConfigDoc args = Engine.FromArguments(new[] { "--gridmode=true" }, ("Startup", "gridmode", null));
            file.Merge(args);
            Assert.That(file.Section("Startup").Get("gridmode"), Is.EqualTo("true"));
            Assert.That(file.Section("Startup").Get("inifile"), Is.EqualTo("Halcyon.ini"));
        }
    }
}
