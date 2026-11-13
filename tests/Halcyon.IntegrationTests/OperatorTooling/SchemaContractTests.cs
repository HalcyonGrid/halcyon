/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.OperatorTooling
{
    /// <summary>
    /// Canary for the database tables and columns that website-toolkit website tooling reads and
    /// writes directly (ADR 0017 for the evidence, ADR 0018 for the stance). Not a guard: a
    /// deliberate change edits SchemaContract.tsv, docs/upgrading.md and the release notes in the
    /// same commit. Additive changes (new columns, new tables) pass.
    /// </summary>
    [TestFixture]
    public class SchemaContractTests
    {
        private sealed class Column
        {
            public string Schema, Table, Name, Type;
        }

        private static List<Column> LoadContract()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "the website toolkit", "SchemaContract.tsv");
            if (!File.Exists(path))
                path = Path.Combine(AppContext.BaseDirectory, "SchemaContract.tsv");

            return File.ReadAllLines(path)
                .Where(l => l.Length > 0 && l[0] != '#')
                .Select(l => l.Split('\t'))
                .Select(f => new Column { Schema = f[0], Table = f[1], Name = f[2], Type = f[3] })
                .ToList();
        }

        [Test]
        public void ContractFileListsTheTablesOfAdr0017AndTheTwoItMissed()
        {
            string[] expected =
            {
                "agents", "economy_totals", "economy_transaction", "estate_map", "estate_settings", "events",
                "inventoryfolders", "inventoryitems", "land", "offlines", "osagent", "osgroup", "osgroupmembership",
                "osgrouprolemembership", "osrole", "primitems", "prims", "regions", "regionsettings", "userfriends",
                "userpreferences", "users",
            };

            Assert.That(LoadContract().Select(c => c.Table).Distinct().OrderBy(t => t, StringComparer.Ordinal),
                Is.EqualTo(expected));
        }

        [Test]
        public void EveryContractedColumnExistsWithTheSameType()
        {
            var problems = new List<string>();

            foreach (var column in LoadContract())
            {
                string database = column.Schema == "core" ? HalcyonDatabase.CoreDatabase : HalcyonDatabase.RegionDatabase;

                using (var connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
                {
                    connection.Open();
                    using (var command = new MySqlCommand(
                        "SELECT COLUMN_TYPE FROM information_schema.columns WHERE table_schema = @db AND table_name = @t AND column_name = @c",
                        connection))
                    {
                        command.Parameters.AddWithValue("@db", database);
                        command.Parameters.AddWithValue("@t", column.Table);
                        command.Parameters.AddWithValue("@c", column.Name);

                        object actual = command.ExecuteScalar();
                        if (actual == null)
                            problems.Add(column.Schema + "." + column.Table + "." + column.Name + " is missing");
                        else if (!String.Equals(Convert.ToString(actual), column.Type, StringComparison.OrdinalIgnoreCase))
                            problems.Add(column.Schema + "." + column.Table + "." + column.Name + " is " + actual + ", the contract says " + column.Type);
                    }
                }
            }

            Assert.That(problems, Is.Empty,
                "A toolkit-visible column changed. If that is deliberate, update SchemaContract.tsv, docs/upgrading.md and the release notes in the same commit.");
        }
    }
}
