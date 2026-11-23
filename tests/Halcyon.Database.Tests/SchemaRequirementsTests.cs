using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The lowest upgrade a process needs (<see cref="SchemaRequirements"/>, ADR 0047 point 8) held to <c>database/upgrades/</c>: adding a script without moving the constant fails
    /// the build, so a process cannot start on a schema older than the code that reads it, and the constant cannot drift from the scripts.
    /// </summary>
    [TestFixture]
    public class SchemaRequirementsTests
    {
        [Test]
        public void TheCoreConstantIsTheHighestCoreScript()
        {
            Assert.That(SchemaRequirements.Core, Is.EqualTo(SchemaUpgrader.Scripts(SchemaKind.Core).Max(s => s.Version)),
                "a core script was added or removed: move SchemaRequirements.Core with it (every 10.0 process needs the highest script of its own build)");
        }

        [Test]
        public void TheRdbConstantIsTheHighestRdbScript()
        {
            Assert.That(SchemaRequirements.Rdb, Is.EqualTo(SchemaUpgrader.Scripts(SchemaKind.Region).Max(s => s.Version)),
                "an rdb script was added or removed: move SchemaRequirements.Rdb with it (every 10.0 process needs the highest script of its own build)");
        }

        [Test]
        public void NeitherConstantIsBelowTheTenOhLine()
        {
            UpgradeCatalog.MajorLine ten = UpgradeCatalog.Majors().Single(l => l.Major == 10);

            Assert.That(SchemaRequirements.Core, Is.GreaterThanOrEqualTo(ten.Core), "a 10.x process never runs on less than 10.0's schema");
            Assert.That(SchemaRequirements.Rdb, Is.GreaterThanOrEqualTo(ten.Rdb), "a 10.x process never runs on less than 10.0's schema");
        }

        [Test]
        public void TheSeriesNamesAreTheFoldersOfTheScripts()
        {
            Assert.That(SchemaRequirements.CoreSeries, Is.EqualTo(Schemas.SeriesName(SchemaKind.Core)));
            Assert.That(SchemaRequirements.RdbSeries, Is.EqualTo(Schemas.SeriesName(SchemaKind.Region)));
            Assert.That(SchemaGate.MajorSeries, Is.Not.EqualTo(SchemaRequirements.CoreSeries).And.Not.EqualTo(SchemaRequirements.RdbSeries));
        }

        [Test]
        public void TheBaseDumpsRecordEveryScriptTheConstantsNeed()
        {
            // A database made by --init needs nothing upgraded: its dump records every script up to the constant, which is what lets a process start on it.
            foreach ((SchemaKind kind, int needed) in new[] { (SchemaKind.Core, SchemaRequirements.Core), (SchemaKind.Region, SchemaRequirements.Rdb) })
            {
                string dump = Schemas.Read(kind);
                for (int version = 1; version <= needed; version++)
                {
                    Assert.That(dump, Does.Contain("VALUES ('" + Schemas.SeriesName(kind) + "', " + version + ", '"), Schemas.SeriesName(kind) + " " + version + " is recorded by the base dump");
                }
            }
        }
    }
}
