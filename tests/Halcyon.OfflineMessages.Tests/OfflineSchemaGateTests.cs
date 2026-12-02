using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>The offline message service names its database to the schema gate (ADR 0047 point 8): the core series, at the level this build needs, on its own connection string.</summary>
    [TestFixture]
    public class OfflineSchemaGateTests
    {
        [Test]
        public void TheServiceNamesItsCoreDatabaseAtTheLevelTheBuildNeeds()
        {
            OfflineSettings settings = new OfflineSettings { CoreConnectionString = "Server=db;Database=core;" };

            SchemaTarget[] targets = OfflineService.Definition.SchemaTargets(settings).ToArray();

            Assert.That(targets, Has.Length.EqualTo(1));
            Assert.That(targets[0].ConnectionString, Is.EqualTo("Server=db;Database=core;"));
            Assert.That(targets[0].Series, Is.EqualTo(SchemaRequirements.CoreSeries));
            Assert.That(targets[0].Needed, Is.EqualTo(SchemaRequirements.Core));
        }
    }
}
