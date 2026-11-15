/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Linq;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;
using Halcyon.Data.Inventory.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The inventory skeleton and what the login does to an account's folders (handoff brief 27 items 2 and 4),
    /// against the storage classes and MySQL. Every account here is made with a new random ID, so the tests share a database.
    /// </summary>
    [TestFixture]
    public class InventoryAccountTests
    {
        private static readonly string[] s_viewerNames = { "Favorites", "Current Outfit", "My Outfits", "Received Items", "Settings", "Materials" };
        private static readonly short[] s_viewerTypes = { 23, 46, 48, 50, 56, 57 };

        private MySqlInventoryStorage m_storage;

        [SetUp]
        public void SetUp()
        {
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
        }

        // ---- fixtures ----

        /// <summary>The skeleton an account had before brief 27: the root and the 14 folders.</summary>
        internal static List<InventoryFolderBase> StoreOldSkeleton(MySqlInventoryStorage storage, UUID owner)
        {
            List<InventoryFolderBase> all = InventorySkeleton.Create(owner)
                .Where(f => f.ParentID == UUID.Zero || !s_viewerTypes.Contains(f.Type)).ToList();
            foreach (InventoryFolderBase folder in all)
                storage.CreateFolder(folder);
            return all;
        }

        internal static void Execute(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach (var p in parameters)
                        command.Parameters.AddWithValue(p.Name, p.Value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static string Snapshot(IEnumerable<InventoryFolderBase> folders)
        {
            return string.Join("\n", folders.OrderBy(f => f.ID.ToString()).Select(f => f.ID + "|" + f.Name + "|" + f.Type + "|" + f.ParentID + "|" + f.Owner));
        }

        // ---- the one definition ----

        [Test]
        public void TheSkeletonHasTheRootTheFourteenAndTheSixTheViewerCreates()
        {
            UUID owner = UUID.Random();
            List<InventoryFolderBase> folders = InventorySkeleton.Create(owner);

            Assert.That(folders.Count, Is.EqualTo(21));
            Assert.That(folders[0].ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(folders[0].Type, Is.EqualTo((short)8));
            Assert.That(folders[0].Name, Is.EqualTo("My Inventory"));
            Assert.That(folders.Skip(1).All(f => f.ParentID == folders[0].ID), Is.True, "all directly under the root");
            Assert.That(folders.Skip(1).Select(f => f.Type).Distinct().Count(), Is.EqualTo(20), "one folder of each type");
            Assert.That(folders.All(f => f.Owner == owner && f.Version == 1 && f.ID != UUID.Zero), Is.True);

            for (int i = 0; i < s_viewerNames.Length; i++)
            {
                InventoryFolderBase folder = folders.Single(f => f.Type == s_viewerTypes[i]);
                Assert.That(folder.Name, Is.EqualTo(s_viewerNames[i]));
            }
        }

        [Test]
        public void ANewAccountStoredFromTheSkeletonHasAllTwentyOneFolders()
        {
            UUID owner = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(owner))
                m_storage.CreateFolder(folder);

            List<InventoryFolderBase> skeleton = m_storage.GetInventorySkeleton(owner);
            Assert.That(skeleton.Count, Is.EqualTo(21));
            Assert.That(InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner), Is.Empty, "a new account needs nothing at login");
        }

        // ---- at login ----

        [Test]
        public void AnOldStyleAccountGetsTheSixAtLoginAndNothingElseChanges()
        {
            UUID owner = UUID.Random();
            List<InventoryFolderBase> before = StoreOldSkeleton(m_storage, owner);
            Assert.That(before.Count, Is.EqualTo(15));
            Assert.That(m_storage.GetInventorySkeleton(owner).Count, Is.EqualTo(15));

            List<InventoryFolderBase> created = InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner);

            Assert.That(created.Select(f => f.Name), Is.EquivalentTo(s_viewerNames));
            List<InventoryFolderBase> after = m_storage.GetInventorySkeleton(owner);
            Assert.That(after.Count, Is.EqualTo(21));

            InventoryFolderBase root = before.Single(f => f.ParentID == UUID.Zero);
            foreach (InventoryFolderBase folder in created)
                Assert.That(after.Single(f => f.ID == folder.ID).ParentID, Is.EqualTo(root.ID), folder.Name + " is directly under the root");

            // Every folder the account had is as it was: same ID, name, type, parent and owner.
            Assert.That(Snapshot(after.Where(f => before.Any(b => b.ID == f.ID))), Is.EqualTo(Snapshot(before)));
        }

        [Test]
        public void ASecondLoginCreatesNothing()
        {
            UUID owner = UUID.Random();
            StoreOldSkeleton(m_storage, owner);

            Assert.That(InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner).Count, Is.EqualTo(6));
            string once = Snapshot(m_storage.GetAllFolders(owner));
            ushort rootVersion = m_storage.GetInventorySkeleton(owner)[0].Version;

            Assert.That(InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner), Is.Empty);
            Assert.That(Snapshot(m_storage.GetAllFolders(owner)), Is.EqualTo(once));
            Assert.That(m_storage.GetInventorySkeleton(owner)[0].Version, Is.EqualTo(rootVersion), "nothing was written");
        }

        [Test]
        public void AnAccountThatHasSomeOfTheSixGetsOnlyTheOthers()
        {
            // What the website toolkit writes (and an older viewer's first login adds): Current Outfit, My Outfits and Favorites are there.
            UUID owner = UUID.Random();
            List<InventoryFolderBase> folders = InventorySkeleton.Create(owner)
                .Where(f => f.ParentID == UUID.Zero || f.Type != 50 && f.Type != 56 && f.Type != 57).ToList();
            foreach (InventoryFolderBase folder in folders)
                m_storage.CreateFolder(folder);

            List<InventoryFolderBase> created = InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner);

            Assert.That(created.Select(f => f.Name), Is.EquivalentTo(new[] { "Received Items", "Settings", "Materials" }));
            Assert.That(m_storage.GetInventorySkeleton(owner).Count, Is.EqualTo(21));
        }

        [Test]
        public void AFolderTheUserRenamedOrFilledIsNotTouchedAndIsNotDuplicated()
        {
            UUID owner = UUID.Random();
            StoreOldSkeleton(m_storage, owner);
            InventoryFolderBase root = m_storage.GetInventorySkeleton(owner)[0];

            // The user's own "Favorites" (type 23), renamed, and a folder of theirs that merely has the name "Settings" with an ordinary type.
            InventoryFolderBase renamed = InventorySkeleton.NewFolder(owner, root.ID, "my best things", 23);
            m_storage.CreateFolder(renamed);
            InventoryFolderBase lookalike = InventorySkeleton.NewFolder(owner, root.ID, "Settings", -1);
            m_storage.CreateFolder(lookalike);

            List<InventoryFolderBase> created = InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner);

            Assert.That(created.Select(f => f.Type), Is.EquivalentTo(new short[] { 46, 48, 50, 56, 57 }), "no second Favorites");
            Assert.That(m_storage.GetFolderAttributes(renamed.ID).Name, Is.EqualTo("my best things"));
            Assert.That(m_storage.GetFolderAttributes(lookalike.ID).Type, Is.EqualTo((short)-1));
        }

        [Test]
        public void ADatabaseThatCannotBeReadIsAnErrorNotAnAccountWithNoRoot()
        {
            MySqlInventoryStorage broken = new MySqlInventoryStorage(HalcyonDatabase.ServerConnectionString + "Database=no_such_database;");
            Assert.That(() => InventoryAccountMaintenance.EnsureSystemFolders(broken, UUID.Random()), Throws.Exception);
        }
    }
}
