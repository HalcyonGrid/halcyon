// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Data.MySQL;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>The statement of a whole-row writer (handoff brief 123 item G4): every column named, in the insert list and in the update list, the key columns only in the first.</summary>
    [TestFixture]
    public sealed class NamedColumnUpsertTests
    {
        [Test]
        public void ARowIsAnInsertThatUpdatesEveryColumnButItsKey()
        {
            string sql = NamedColumnUpsert.Build("things", new[] { "id", "name", "size" }, new[] { "id" });

            Assert.That(sql, Is.EqualTo("INSERT INTO things (id, name, size) VALUES (?id, ?name, ?size) ON DUPLICATE KEY UPDATE name = VALUES(name), size = VALUES(size)"));
        }

        [Test]
        public void AColumnTakesTheValueItIsGiven()
        {
            string sql = NamedColumnUpsert.Build("sessions", new[] { "id", "ended" }, new[] { "?id", "NULL" }, new[] { "id" });

            Assert.That(sql, Is.EqualTo("INSERT INTO sessions (id, ended) VALUES (?id, NULL) ON DUPLICATE KEY UPDATE ended = VALUES(ended)"));
        }

        [Test]
        public void AKeyOfSeveralColumnsIsLeftOutOfTheUpdateList()
        {
            string sql = NamedColumnUpsert.Build("outfits", new[] { "owner", "outfit", "height" }, new[] { "owner", "outfit" });

            Assert.That(sql, Does.EndWith("ON DUPLICATE KEY UPDATE height = VALUES(height)"));
        }

        [Test]
        public void SeveralRowsAreOneStatement()
        {
            string sql = NamedColumnUpsert.BuildRows("t", new[] { "a", "b" }, new[] { new[] { "?a1", "?b1" }, new[] { "?a2", "?b2" } }, new[] { "a" });

            Assert.That(sql, Is.EqualTo("INSERT INTO t (a, b) VALUES (?a1, ?b1), (?a2, ?b2) ON DUPLICATE KEY UPDATE b = VALUES(b)"));
        }

        [Test]
        public void AKeyIsFoundWhateverItsCase()
        {
            string sql = NamedColumnUpsert.Build("t", new[] { "UUID", "name" }, new[] { "uuid" });

            Assert.That(sql, Does.EndWith("UPDATE name = VALUES(name)"));
        }

        [Test]
        public void AStatementThatCouldNotBeWrittenWholeIsRefused()
        {
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new string[0], new[] { "a" }), "no columns");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new[] { "a", "b" }, new string[0]), "no key");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new[] { "a", "b" }, new[] { "c" }), "a key that is not written");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new[] { "a" }, new[] { "a" }), "nothing to update");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new[] { "a", "a" }, new[] { "a" }), "a column named twice");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build("t", new[] { "a", "b" }, new[] { "?a" }, new[] { "a" }), "a value short");
            Assert.Throws<ArgumentException>(() => NamedColumnUpsert.Build(" ", new[] { "a", "b" }, new[] { "a" }), "no table");
        }
    }
}
