using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>The offline service's metrics carry the <c>service.name</c> that docs/metrics.md lists (ADR 0038).</summary>
    [TestFixture]
    public class OfflineMetricsNameTests
    {
        [Test]
        public void TheServiceNameOfItsMetricsIsHalcyonOfflineMessages()
        {
            Assert.That(OfflineService.Definition.MetricsServiceName, Is.EqualTo("halcyon-offlinemessages"));
        }
    }
}
