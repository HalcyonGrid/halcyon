using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <c>Util.CleanString</c> cuts a name or description a viewer sent at its first NUL, CR or LF. It used to look for them with the
    /// culture-sensitive <c>string.IndexOf(string)</c>, which on .NET 5 and later with ICU finds "\0" at index 0 of any string
    /// (the NUL is ignorable), so every name and description a viewer sent over UDP (<c>ObjectName</c>, <c>ObjectDescription</c>)
    /// became empty on Linux.
    /// </summary>
    [TestFixture]
    public class UtilCleanStringTests
    {
        [Test]
        public void AStringWithNoTerminatorIsKept()
        {
            Assert.That(Util.CleanString("a box named 5"), Is.EqualTo("a box named 5"));
            Assert.That(Util.CleanString(""), Is.EqualTo(""));
            Assert.That(Util.CleanString(null), Is.EqualTo(""));
        }

        [Test]
        public void AStringIsCutAtItsFirstNulCrOrLf()
        {
            Assert.That(Util.CleanString("name\0junk"), Is.EqualTo("name"));
            Assert.That(Util.CleanString("two\nlines"), Is.EqualTo("two"));
            Assert.That(Util.CleanString("two\r\nlines"), Is.EqualTo("two"));
            Assert.That(Util.CleanString("\0"), Is.EqualTo(""));
        }
    }
}
