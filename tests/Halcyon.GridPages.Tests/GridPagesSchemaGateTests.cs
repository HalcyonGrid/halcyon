using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The grid pages name the core database to the schema gate when they read it (ADR 0047 point 8); with no connection string there is no database and nothing to check.</summary>
    [TestFixture]
    public class GridPagesSchemaGateTests
    {
        [Test]
        public void TheServiceNamesItsCoreDatabaseAtTheLevelTheBuildNeeds()
        {
            GridPagesSettings settings = new GridPagesSettings { CoreConnectionString = "Server=db;Database=core;" };

            SchemaTarget[] targets = GridPagesService.Definition.SchemaTargets(settings).ToArray();

            Assert.That(targets, Has.Length.EqualTo(1));
            Assert.That(targets[0].ConnectionString, Is.EqualTo("Server=db;Database=core;"));
            Assert.That(targets[0].Series, Is.EqualTo(SchemaRequirements.CoreSeries));
            Assert.That(targets[0].Needed, Is.EqualTo(SchemaRequirements.Core));
        }

        [Test]
        public void ANoDatabaseConfigurationIsNeverRead()
        {
            int reads = 0;

            string refusal = SchemaGate.Refusal(GridPagesService.Definition.SchemaTargets(new GridPagesSettings()), 10, _ => { reads++; return SchemaState.NoTable; }, _ => { });

            Assert.That(refusal, Is.Null);
            Assert.That(reads, Is.EqualTo(0));
        }
    }
}
