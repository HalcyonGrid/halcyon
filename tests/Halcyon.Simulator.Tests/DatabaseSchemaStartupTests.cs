using System.Linq;
using Halcyon.ApplicationPlugins.DatabaseSchema;
using Halcyon.Data;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The simulator's schema gate (ADR 0047 point 8, handoff brief 65 R3): the databases it names (the core series through the core, inventory and estate connections; the rdb series through
    /// the region storage connection) and that it is the first start-up step. What the refusal says and the exit code are SchemaGateTests; the process refusing is SchemaGateProcessTests.
    /// </summary>
    [TestFixture]
    public class DatabaseSchemaStartupTests
    {
        private static ConfigSettings Settings()
        {
            return new ConfigSettings
            {
                CoreConnectionString = "Server=db;Database=core;",
                InventorySource = "Server=db;Database=inv;",
                EstateConnectionString = "Server=db;Database=estate;",
                StorageConnectionString = "Server=db;Database=rdb;",
            };
        }

        [Test]
        public void TheCoreSeriesIsReadThroughTheCoreInventoryAndEstateConnectionsAndTheRdbSeriesThroughStorage()
        {
            SchemaTarget[] targets = DatabaseSchemaStartup.Targets(Settings()).ToArray();

            Assert.That(targets.Where(t => t.Series == "core").Select(t => t.ConnectionString),
                Is.EqualTo(new[] { "Server=db;Database=core;", "Server=db;Database=inv;", "Server=db;Database=estate;" }));
            Assert.That(targets.Where(t => t.Series == "rdb").Select(t => t.ConnectionString), Is.EqualTo(new[] { "Server=db;Database=rdb;" }));
            Assert.That(targets.Where(t => t.Series == "core").Select(t => t.Needed), Is.All.EqualTo(SchemaRequirements.Core));
            Assert.That(targets.Where(t => t.Series == "rdb").Select(t => t.Needed), Is.All.EqualTo(SchemaRequirements.Rdb));
        }

        [Test]
        public void ASchemaMadeWithTypeBothIsOneDatabaseReadOnceForBothSeries()
        {
            // The core, inventory, estate and storage strings are one schema (the toolkit's recipe, hc-database --type both): one read, both series checked.
            ConfigSettings both = new ConfigSettings
            {
                CoreConnectionString = "Server=db;Database=halcyon;",
                InventorySource = "Server=db;Database=halcyon;",
                EstateConnectionString = "Server=db;Database=halcyon;",
                StorageConnectionString = "Server=db;Database=halcyon;",
            };
            int reads = 0;
            SchemaState state = new SchemaState(true, Enumerable.Range(1, SchemaRequirements.Core).Select(v => new System.Collections.Generic.KeyValuePair<string, int>("core", v))
                .Concat(Enumerable.Range(1, SchemaRequirements.Rdb - 1).Select(v => new System.Collections.Generic.KeyValuePair<string, int>("rdb", v))));

            string refusal = SchemaGate.Refusal(DatabaseSchemaStartup.Targets(both), 10, _ => { reads++; return state; }, _ => { });

            Assert.That(reads, Is.EqualTo(1));
            Assert.That(refusal, Does.Contain("rdb database schema is at upgrade " + (SchemaRequirements.Rdb - 1)));
        }

        [Test]
        public void ASettingThatIsNotSetIsNotADatabase()
        {
            ConfigSettings none = new ConfigSettings();

            Assert.That(SchemaGate.Refusal(DatabaseSchemaStartup.Targets(none), 10, _ => SchemaState.NoTable, _ => { }), Is.Null);
        }
    }
}
