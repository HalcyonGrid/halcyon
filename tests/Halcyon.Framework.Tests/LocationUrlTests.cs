using NUnit.Framework;

using LibreMetaverse;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The teleport link in an inventory offer's message (HalcyonGrid/halcyon#139): a grid that has not set
    /// <c>slurl_base</c> must not be sent to another grid's web site.
    /// </summary>
    [TestFixture]
    [NonParallelizable] // Util.LocationURLPrefix is process-wide
    public class LocationUrlTests
    {
        private string _saved;

        [SetUp]
        public void Save() => _saved = Util.LocationURLPrefix;

        [TearDown]
        public void Restore() => Util.LocationURLPrefix = _saved;

        [Test]
        public void TheDefaultPrefixNamesNoOtherGrid()
        {
            var url = Util.LocationURL("Test Region", new Vector3(128.5f, 64f, 22f));

            Assert.That(url, Does.Not.Contain("inworldz").IgnoreCase);
            Assert.That(url, Does.Not.Contain("://"));
            Assert.That(url, Is.EqualTo("Test%20Region/128/64/22"));
        }

        [TestCase("http://places.example.org/")]
        [TestCase("http://places.example.org")]
        public void AConfiguredPrefixIsUsed(string prefix)
        {
            Util.LocationURLPrefix = prefix;

            var url = Util.LocationURL("Test Region", new Vector3(1f, 2f, 3f));

            Assert.That(url, Is.EqualTo("http://places.example.org/Test%20Region/1/2/3"));
        }
    }
}
