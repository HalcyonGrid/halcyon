using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework.Names;
using Halcyon.Framework.Tests.Health;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary><c>[NamePolicy] Confusables</c>: a configuration that does not set it gets <c>refuse</c> and no warning; a value that is not one of the three words is warned about and means <c>refuse</c>.</summary>
    [TestFixture]
    public class NamePolicySettingsTests
    {
        private static (ConfusablesMode Mode, bool Warned) Read(IConfigSource source)
        {
            using (LogCapture log = new LogCapture(log4net.Core.Level.Warn))
            {
                ConfusablesMode mode = NamePolicySettings.From(source).Mode;
                return (mode, log.Events.Any(e => e.RenderedMessage.Contains("Confusables")));
            }
        }

        [Test]
        public void NoSectionIsTheDefaultAndNothingToSay()
        {
            Assert.That(Read(new ConfigSource()), Is.EqualTo((ConfusablesMode.Refuse, false)));
        }

        [Test]
        public void ASectionWithoutTheKeyIsTheDefaultAndNothingToSay()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("NamePolicy");

            Assert.That(Read(source), Is.EqualTo((ConfusablesMode.Refuse, false)));
        }

        [TestCase("warn", ConfusablesMode.Warn, false)]
        [TestCase("off", ConfusablesMode.Off, false)]
        [TestCase("refused", ConfusablesMode.Refuse, true)]
        [TestCase("", ConfusablesMode.Refuse, true)]
        public void AValueThatIsSetIsReadAndAWrongOneIsWarnedAbout(string value, ConfusablesMode expected, bool warned)
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("NamePolicy").Set("Confusables", value);

            Assert.That(Read(source), Is.EqualTo((expected, warned)));
        }
    }
}
