using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The schema gate's decisions (ADR 0047 point 8, handoff brief 65 R3): below, equal and newer than a process needs, a hole, a newer major, no
    /// <c>major</c> row, no <c>schema_version</c> table, a database that cannot be read, and what the refusal says (and never says). No database: the
    /// reading of a real one is in Halcyon.IntegrationTests.
    /// </summary>
    [TestFixture]
    public class SchemaGateTests
    {
        private const string Connection = "Server=db.example.invalid;Port=3306;Database=secret_schema;User ID=halcyon;Password=hunter2";

        private static SchemaState Rows(params (string series, int version)[] rows)
        {
            return new SchemaState(true, rows.Select(r => new KeyValuePair<string, int>(r.series, r.version)));
        }

        private static (string, int)[] Series(string series, int from, int to)
        {
            return Enumerable.Range(from, to - from + 1).Select(v => (series, v)).ToArray();
        }

        private static string Refusal(SchemaState state, string series = "core", int needed = 21, int major = 10)
        {
            return SchemaGate.Refusal(state, series, needed, major);
        }

        [Test]
        public void ALevelBelowWhatTheProcessNeedsIsRefused()
        {
            string refusal = Refusal(Rows(Series("core", 1, 18)));

            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal, Does.Contain("core").And.Contain("upgrade 18").And.Contain("needs upgrade 21"));
            Assert.That(refusal, Does.Contain("hc-database --upgrade --type core"));
        }

        [Test]
        public void ALevelEqualToWhatTheProcessNeedsStarts()
        {
            Assert.That(Refusal(Rows(Series("core", 1, 21))), Is.Null);
        }

        [Test]
        public void ANewerLevelOfTheSameMajorIsNeverRefused()
        {
            // The rollback: the databases were upgraded by the next minor and the code went back one.
            Assert.That(Refusal(Rows(Series("core", 1, 24))), Is.Null);
            Assert.That(Refusal(Rows(Series("core", 1, 24).Append(("major", 10)).ToArray())), Is.Null);
        }

        [Test]
        public void AHoleCountsAsNotApplied()
        {
            // 1 to 5 and 7: the level is 5, and a script that never ran is not made up for by one above it.
            (string, int)[] rows = Series("core", 1, 5).Append(("core", 7)).ToArray();

            string refusal = Refusal(Rows(rows), needed: 7);

            Assert.That(refusal, Does.Contain("upgrade 5").And.Contain("needs upgrade 7"));
        }

        [Test]
        public void AHoleBelowTheNeededLevelIsRefusedEvenWhenTheNeededVersionIsPresent()
        {
            (string, int)[] rows = Series("core", 1, 21).Where(r => r.Item2 != 12).ToArray();

            string refusal = Refusal(Rows(rows));

            Assert.That(refusal, Does.Contain("upgrade 11").And.Contain("needs upgrade 21"));
        }

        [TestCase(new int[0], 0)]
        [TestCase(new[] { 2, 3 }, 0)]
        [TestCase(new[] { 1, 2, 3 }, 3)]
        [TestCase(new[] { 1, 2, 4 }, 2)]
        [TestCase(new[] { 3, 1, 2, 2 }, 3)]
        public void TheLevelIsTheHighestVersionBelowTheFirstMissingOne(int[] versions, int level)
        {
            Assert.That(SchemaGate.LevelOf(versions), Is.EqualTo(level));
        }

        [Test]
        public void EachSeriesIsReadOnItsOwn()
        {
            SchemaState state = Rows(Series("core", 1, 21).Concat(Series("rdb", 1, 2)).ToArray());

            Assert.That(Refusal(state, "core", 21), Is.Null);
            Assert.That(Refusal(state, "rdb", 4), Does.Contain("rdb database schema").And.Contain("upgrade 2").And.Contain("hc-database --upgrade --type rdb"));
        }

        [Test]
        public void ADatabaseWithNoMajorRowCountsAsTens()
        {
            SchemaState state = Rows(Series("core", 1, 21));

            Assert.That(state.DatabaseMajor, Is.EqualTo(10));
            Assert.That(Refusal(state, major: 10), Is.Null);
        }

        [Test]
        public void ADatabaseOfANewerMajorIsRefusedWhateverItsLevels()
        {
            SchemaState state = Rows(Series("core", 1, 40).Append(("major", 10)).Append(("major", 11)).ToArray());

            string refusal = Refusal(state, major: 10);

            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal, Does.Contain("Halcyon 11").And.Contain("Halcyon 10"));
            Assert.That(refusal, Does.Not.Contain("hc-database --upgrade"), "an upgrade of this major cannot help: the tool refuses a newer major as well");
        }

        [Test]
        public void AnOlderMajorRowIsNotARefusal()
        {
            // The same schema seen by an 11 process after a 10 upgrade: the highest row decides, and a lower one is only history.
            SchemaState state = Rows(Series("core", 1, 21).Append(("major", 10)).ToArray());

            Assert.That(Refusal(state, major: 11), Is.Null);
        }

        [Test]
        public void ADatabaseWithNoSchemaVersionTableIsRefusedWithTheSameMessage()
        {
            string noTable = Refusal(SchemaState.NoTable);
            string empty = Refusal(Rows());

            Assert.That(noTable, Is.Not.Null);
            Assert.That(noTable, Is.EqualTo(empty), "a database that never recorded an upgrade says the same: upgrade 0, run hc-database");
            Assert.That(noTable, Does.Contain("upgrade 0").And.Contain("hc-database --upgrade --type core"));
        }

        [Test]
        public void TheRefusalNamesNeitherTheConnectionNorTheHostNorTheSchemaNorSql()
        {
            string refusal = SchemaGate.Refusal(new[] { SchemaTarget.Core(Connection) }, 10, _ => SchemaState.NoTable, _ => { });

            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal, Does.Not.Contain("db.example.invalid").And.Not.Contain("secret_schema").And.Not.Contain("hunter2").And.Not.Contain("halcyon;"));
            Assert.That(refusal, Does.Not.Contain("SELECT").And.Not.Contain("schema_version").And.Not.Contain("Server="));
            Assert.That(refusal, Does.Not.Contain("\n"), "one log line");
        }

        [Test]
        public void ADatabaseIsReadOnceHoweverManySeriesAndSpellingsPointAtIt()
        {
            int reads = 0;
            SchemaState state = Rows(Series("core", 1, 21).Concat(Series("rdb", 1, 4)).ToArray());

            string refusal = SchemaGate.Refusal(new[]
            {
                SchemaTarget.Core(Connection),
                SchemaTarget.Rdb(Connection),
                SchemaTarget.Core(Connection),
                SchemaTarget.Core("Password=hunter2;User ID=halcyon;Database=secret_schema;Port=3306;Server=db.example.invalid"),
            }, 10, _ => { reads++; return state; }, _ => { });

            Assert.That(refusal, Is.Null);
            Assert.That(reads, Is.EqualTo(1), "a schema made with --type both is one database");
        }

        [Test]
        public void TwoDatabasesAreReadOnceEach()
        {
            List<string> reads = new List<string>();

            SchemaGate.Refusal(new[] { SchemaTarget.Core("Server=a;Database=core"), SchemaTarget.Rdb("Server=a;Database=rdb"), SchemaTarget.Core("Server=a;Database=core") }, 10,
                connection => { reads.Add(connection); return Rows(Series("core", 1, 21).Concat(Series("rdb", 1, 4)).ToArray()); }, _ => { });

            Assert.That(reads, Is.EqualTo(new[] { "Server=a;Database=core", "Server=a;Database=rdb" }));
        }

        [Test]
        public void TheSeriesOfOneDatabaseAreEachChecked()
        {
            // "both": the core series is fine and the rdb series is behind in the same schema.
            SchemaState state = Rows(Series("core", 1, 21).Concat(Series("rdb", 1, 3)).ToArray());

            string refusal = SchemaGate.Refusal(new[] { SchemaTarget.Core(Connection), SchemaTarget.Rdb(Connection) }, 10, _ => state, _ => { });

            Assert.That(refusal, Does.Contain("rdb").And.Contain("upgrade 3").And.Contain("needs upgrade 4"));
        }

        [Test]
        public void ADatabaseThatCannotBeReadIsNotRefusedAndIsReportedByTheTypeOnly()
        {
            List<string> unchecked_ = new List<string>();

            string refusal = SchemaGate.Refusal(new[] { SchemaTarget.Core(Connection) }, 10,
                _ => throw new InvalidOperationException("Unable to connect to any of the specified MySQL hosts: db.example.invalid hunter2"), unchecked_.Add);

            Assert.That(refusal, Is.Null, "an unreachable database is handled as it was before the gate: the process goes on and meets it where it always did");
            Assert.That(unchecked_, Is.EqualTo(new[] { "InvalidOperationException" }));
        }

        [Test]
        public void ATargetWithNoConnectionStringIsNotRead()
        {
            int reads = 0;

            string refusal = SchemaGate.Refusal(new[] { SchemaTarget.Core(""), SchemaTarget.Core("   ") }, 10, _ => { reads++; return SchemaState.NoTable; }, _ => { });

            Assert.That(refusal, Is.Null);
            Assert.That(reads, Is.EqualTo(0));
        }

        [Test]
        public void TheFirstRefusalIsTheOnlyOne()
        {
            string refusal = SchemaGate.Refusal(new[] { SchemaTarget.Core("Server=a;Database=core"), SchemaTarget.Rdb("Server=a;Database=rdb") }, 10, _ => SchemaState.NoTable, _ => { });

            Assert.That(refusal, Does.Contain("core"));
            Assert.That(refusal, Does.Not.Contain("rdb"));
        }

        [Test]
        public void TheExitCodeIsTheConfigurationCodeOfEveryProcess()
        {
            Assert.That(SchemaGate.ExitCode, Is.EqualTo(1));
        }

        [Test]
        public void PassesIsFalseForARefusalAndTrueOtherwise()
        {
            Assert.That(SchemaGate.Passes("TEST", new[] { SchemaTarget.Core(Connection) }, 10, _ => Rows(Series("core", 1, 20))), Is.False);
            Assert.That(SchemaGate.Passes("TEST", new[] { SchemaTarget.Core(Connection) }, 10, _ => Rows(Series("core", 1, 21))), Is.True);
            Assert.That(SchemaGate.Passes("TEST", new[] { SchemaTarget.Core(Connection) }, 10, _ => throw new TimeoutException()), Is.True);
        }
    }
}
