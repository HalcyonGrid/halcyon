using System.Text;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>How the goldens are compared on a machine whose line ending is CR LF.</summary>
    [TestFixture]
    public class GoldenLineEndTests
    {
        [TestCase("a\r\nb\r\n", "a\nb\n")]
        [TestCase("a\nb\n", "a\nb\n")]
        [TestCase("a\rb\r", "a\rb\r")]
        [TestCase("a\r\r\nb", "a\r\nb")]
        [TestCase("", "")]
        public void OnlyAPairIsOneLineFeed(string text, string expected)
        {
            Assert.That(Encoding.ASCII.GetString(Golden.WithLineFeeds(Encoding.ASCII.GetBytes(text))), Is.EqualTo(expected));
        }
    }
}
