using System.Globalization;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// What the typed getters do with text. ADR 0016 depends on one answer: Nini THROWS on a malformed value,
    /// also when a default was supplied (the default is only for a missing key). It never silently returns the default.
    /// </summary>
    public class TypedGetterCharacterization : EngineTestBase
    {
        public TypedGetterCharacterization(IConfigEngine engine) : base(engine) { }

        private IConfigSection With(string value)
        {
            IConfigDoc doc = Engine.NewEmpty();
            IConfigSection s = doc.AddSection("S");
            s.Set("k", value);
            return s;
        }

        [TestCase("42", "Int32:42")]
        [TestCase("-7", "Int32:-7")]
        [TestCase("+7", "Int32:7")]
        [TestCase("  42  ", "Int32:42")]
        [TestCase("0123", "Int32:123")]
        [TestCase("2147483647", "Int32:2147483647")]
        public void GetIntAcceptsWhatConvertToInt32Accepts(string text, string expected)
        {
            Assert.That(Outcome(() => With(text).GetInt("k")), Is.EqualTo(expected));
        }

        [TestCase("ten")]
        [TestCase("")]
        [TestCase("4.5")]
        [TestCase("0x10")]
        [TestCase("1e3")]
        [TestCase("1 000")]
        public void GetIntOnMalformedTextThrowsFormatExceptionWhenThereIsNoDefault(string text)
        {
            Assert.That(Outcome(() => With(text).GetInt("k")), Is.EqualTo("throws FormatException"));
            // Deliberate difference (ADR 0016): with a default supplied, Halcyon.Configuration warns in the log and returns it.
            Assert.That(Outcome(() => With(text).GetInt("k", 99)), Is.EqualTo(IsNini ? "throws FormatException" : "Int32:99"));
        }

        [Test]
        public void GetIntOverflowThrowsOverflowException()
        {
            Assert.That(Outcome(() => With("2147483648").GetInt("k")), Is.EqualTo("throws OverflowException"));
        }

        [Test]
        public void GetLongAcceptsWhatGetIntRejectsForSize()
        {
            Assert.That(Outcome(() => With("2147483648").GetLong("k")), Is.EqualTo("Int64:2147483648"));
            Assert.That(Outcome(() => With("nope").GetLong("k", 5)), Is.EqualTo(IsNini ? "throws FormatException" : "Int64:5"), "deliberate difference");
        }

        [TestCase("1.5", "Single:1.5")]
        [TestCase("-0.25", "Single:-0.25")]
        [TestCase("3", "Single:3")]
        [TestCase("1e3", "Single:1000")]
        [TestCase(" 2.5 ", "Single:2.5")]
        public void GetFloatReadsWithTheInvariantCulture(string text, string expected)
        {
            Assert.That(Outcome(() => With(text).GetFloat("k")), Is.EqualTo(expected));
        }

        [TestCase("1,5")]
        [TestCase("abc")]
        [TestCase("")]
        public void GetFloatOnMalformedTextThrows(string text)
        {
            // "1,5" is read as 15 by NumberStyles.Float? No: Convert.ToSingle uses AllowThousands, so "1,5" is 15.
            string outcome = Outcome(() => With(text).GetFloat("k"));
            if (text == "1,5")
                Assert.That(outcome, Is.EqualTo("Single:15"));
            else
                Assert.That(outcome, Is.EqualTo("throws FormatException"));
        }

        [Test]
        public void GetDoubleReadsNanAndInfinityText()
        {
            Assert.That(Outcome(() => With("NaN").GetDouble("k")), Is.EqualTo("Double:NaN"));
            Assert.That(Outcome(() => With("Infinity").GetDouble("k")), Is.EqualTo("Double:Infinity"));
            Assert.That(Outcome(() => With("0.1").GetDouble("k")), Is.EqualTo("Double:0.1"));
        }

        [Test]
        public void GetBooleanAcceptsOnlyTrueAndFalseAnyCase()
        {
            Assert.That(With("true").GetBoolean("k"), Is.True);
            Assert.That(With("True").GetBoolean("k"), Is.True);
            Assert.That(With("FALSE").GetBoolean("k"), Is.False);
        }

        [TestCase("yes")]
        [TestCase("no")]
        [TestCase("on")]
        [TestCase("1")]
        [TestCase("0")]
        [TestCase("")]
        [TestCase("tru")]
        [TestCase(" true ")]
        public void GetBooleanOnAnythingElseThrowsArgumentException(string text)
        {
            Assert.That(Outcome(() => With(text).GetBoolean("k")), Is.EqualTo("throws ArgumentException"));
            Assert.That(Outcome(() => With(text).GetBoolean("k", true)), Is.EqualTo(IsNini ? "throws ArgumentException" : "Boolean:True"), "deliberate difference");
        }

        [Test]
        public void ABooleanAliasOnTheSourceAddsASpelling()
        {
            // Every executable registers On/Off/True/False/Yes/No on its argument source.
            IConfigDoc doc = Engine.NewEmpty();
            doc.AddBooleanAlias("Yes", true);
            doc.AddBooleanAlias("Off", false);
            IConfigSection s = doc.AddSection("S");
            s.Set("a", "yes");
            s.Set("b", "OFF");
            Assert.That(s.GetBoolean("a"), Is.True);
            Assert.That(s.GetBoolean("b"), Is.False);
        }

        [Test]
        public void MissingKeyWithADefaultReturnsTheDefault()
        {
            IConfigSection s = Engine.NewEmpty().AddSection("S");
            Assert.That(s.GetInt("nope", 7), Is.EqualTo(7));
            Assert.That(s.GetLong("nope", 7L), Is.EqualTo(7L));
            Assert.That(s.GetFloat("nope", 1.5f), Is.EqualTo(1.5f));
            Assert.That(s.GetDouble("nope", 2.5), Is.EqualTo(2.5));
            Assert.That(s.GetBoolean("nope", true), Is.True);
            Assert.That(s.Get("nope", "dflt"), Is.EqualTo("dflt"));
            Assert.That(s.Get("nope"), Is.Null);
        }

        [Test]
        public void MissingKeyWithoutADefaultThrowsArgumentException()
        {
            IConfigSection s = Engine.NewEmpty().AddSection("S");
            Assert.That(Outcome(() => s.GetInt("nope")), Is.EqualTo("throws ArgumentException"));
            Assert.That(Outcome(() => s.GetLong("nope")), Is.EqualTo("throws ArgumentException"));
            Assert.That(Outcome(() => s.GetFloat("nope")), Is.EqualTo("throws ArgumentException"));
            Assert.That(Outcome(() => s.GetDouble("nope")), Is.EqualTo("throws ArgumentException"));
            Assert.That(Outcome(() => s.GetBoolean("nope")), Is.EqualTo("throws ArgumentException"));
        }

        [Test]
        public void ANumberSetFromCodeReadsBackThroughTheGetter()
        {
            IConfigSection s = Engine.NewEmpty().AddSection("S");
            s.Set("i", 5);
            s.Set("b", true);
            s.Set("f", 2.5f);
            Assert.That(s.GetInt("i"), Is.EqualTo(5));
            // Deliberate difference: a boolean is stored as its TOML text, "true", where Nini stored "True".
            Assert.That(s.Get("b"), Is.EqualTo(IsNini ? "True" : "true"));
            Assert.That(s.GetBoolean("b"), Is.True);
            Assert.That(s.Get("f"), Is.EqualTo(2.5f.ToString()));
        }
    }
}
