using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>The instant-message bridge opens the core database (its tables and views are core upgrades 9, 10 and 12), so it names it to the schema gate (ADR 0047 point 8).</summary>
    [TestFixture]
    public class ImBridgeSchemaGateTests
    {
        [Test]
        public void TheBridgeNamesItsCoreDatabaseAtTheLevelTheBuildNeeds()
        {
            ImBridgeSettings settings = new ImBridgeSettings { CoreConnectionString = "Server=db;Database=core;" };

            SchemaTarget[] targets = ImBridgeService.Definition.SchemaTargets(settings).ToArray();

            Assert.That(targets, Has.Length.EqualTo(1));
            Assert.That(targets[0].ConnectionString, Is.EqualTo("Server=db;Database=core;"));
            Assert.That(targets[0].Series, Is.EqualTo(SchemaRequirements.CoreSeries));
            Assert.That(targets[0].Needed, Is.EqualTo(SchemaRequirements.Core));
        }
    }
}
