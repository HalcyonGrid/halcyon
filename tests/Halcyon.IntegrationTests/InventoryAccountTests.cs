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
            int rootVersion = m_storage.GetInventorySkeleton(owner)[0].Version;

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

        // ---- a damaged root (item 4) ----

        private List<InventoryFolderBase> NewAccount(out UUID owner)
        {
            owner = UUID.Random();
            List<InventoryFolderBase> folders = InventorySkeleton.Create(owner);
            foreach (InventoryFolderBase folder in folders)
                m_storage.CreateFolder(folder);
            return folders;
        }

        private static void SetParent(UUID folder, string parent)
        {
            Execute("UPDATE inventoryfolders SET parentFolderID = @p WHERE folderID = @f", ("@p", parent), ("@f", folder.ToString()));
        }

        private static void SetParent(UUID folder, UUID parent)
        {
            SetParent(folder, parent.ToString());
        }

        private static InventoryFolderBase Ordinary(MySqlInventoryStorage storage, UUID owner, UUID parent, string name)
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(owner, parent, name, -1);
            storage.CreateFolder(folder);
            return folder;
        }

        private List<string> CaptureWarnings(Action action)
        {
            log4net.Repository.Hierarchy.Hierarchy hierarchy = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(InventoryAccountMaintenance).Assembly);
            log4net.Appender.MemoryAppender appender = new log4net.Appender.MemoryAppender();
            log4net.Core.Level before = hierarchy.Root.Level;
            log4net.Config.BasicConfigurator.Configure(hierarchy, appender);
            hierarchy.Root.Level = log4net.Core.Level.All;
            try { action(); }
            finally
            {
                hierarchy.Root.RemoveAppender(appender);
                hierarchy.Root.Level = before;
            }
            return appender.GetEvents().Where(e => e.Level >= log4net.Core.Level.Warn).Select(e => e.RenderedMessage).ToList();
        }

        /// <summary>The login's whole preparation, as the login service calls it.</summary>
        private List<string> Login(UUID owner)
        {
            List<string> warnings = CaptureWarnings(() => InventoryAccountMaintenance.PrepareForLogin(m_storage, owner));
            Assert.That(warnings.All(w => w.Contains(owner.ToString())), Is.True, "every change is logged with the agent:\n" + string.Join("\n", warnings));
            return warnings;
        }

        private void AssertReadableWithRoot(UUID owner, InventoryFolderBase expectedRoot, int expectedCount)
        {
            List<InventoryFolderBase> skeleton = m_storage.GetInventorySkeleton(owner);
            Assert.That(skeleton[0].ID, Is.EqualTo(expectedRoot.ID), "the root");
            Assert.That(skeleton.Count(f => f.ParentID == UUID.Zero), Is.EqualTo(1));
            Assert.That(skeleton.Count, Is.EqualTo(expectedCount));
        }

        [Test]
        public void ARootMovedUnderOneOfItsOwnFoldersIsGivenBackItsZeroParent()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase root = account[0];
            InventoryFolderBase objects = account.Single(f => f.Type == 6);
            InventoryFolderBase deeper = Ordinary(m_storage, owner, objects.ID, "deeper");
            SetParent(root.ID, deeper.ID);
            Assert.That(() => m_storage.GetInventorySkeleton(owner), Throws.TypeOf<InventoryStorageException>(), "the damage is real: no folder has a zero parent");

            List<string> warnings = Login(owner);

            Assert.That(warnings, Is.Not.Empty, "a change at warning level");
            AssertReadableWithRoot(owner, root, 22);
            Assert.That(m_storage.GetFolderAttributes(objects.ID).ParentID, Is.EqualTo(root.ID), "its folders are as they were");
            Assert.That(m_storage.GetFolderAttributes(deeper.ID).ParentID, Is.EqualTo(objects.ID));
            Assert.That(m_storage.GetAllFolders(owner).Count, Is.EqualTo(22), "nothing was deleted or added");
        }

        [Test]
        public void ARootMovedUnderAnotherAgentsFolderOrOneThatDoesNotExistIsRepaired()
        {
            UUID stranger = UUID.Random();
            InventoryFolderBase theirRoot = InventorySkeleton.NewFolder(stranger, UUID.Zero, "Their root", 8);
            m_storage.CreateFolder(theirRoot);

            foreach (UUID newParent in new[] { theirRoot.ID, UUID.Random() })
            {
                List<InventoryFolderBase> account = NewAccount(out UUID owner);
                SetParent(account[0].ID, newParent.ToString());

                Login(owner);

                AssertReadableWithRoot(owner, account[0], 21);
            }
            Assert.That(m_storage.GetAllFolders(stranger).Single().ParentID, Is.EqualTo(UUID.Zero), "the other agent's folder is left alone");
        }

        [Test]
        public void ASecondFolderWithAZeroParentIsMovedUnderTheRoot()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase stray = Ordinary(m_storage, owner, UUID.Zero, "stray");
            InventoryFolderBase strayChild = Ordinary(m_storage, owner, stray.ID, "stray child");
            InventoryFolderBase otherStray = Ordinary(m_storage, owner, UUID.Zero, "another stray");

            Login(owner);

            AssertReadableWithRoot(owner, account[0], 21 + 3);
            Assert.That(m_storage.GetFolderAttributes(stray.ID).ParentID, Is.EqualTo(account[0].ID));
            Assert.That(m_storage.GetFolderAttributes(otherStray.ID).ParentID, Is.EqualTo(account[0].ID));
            Assert.That(m_storage.GetFolderAttributes(strayChild.ID).ParentID, Is.EqualTo(stray.ID), "its contents come with it");
        }

        [Test]
        public void ASingleZeroParentFolderThatIsNotTheRootIsLeftAloneAndNothingIsAddedUnderIt()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase notecards = account.Single(f => f.Type == 7);
            InventoryFolderBase stray = Ordinary(m_storage, owner, UUID.Zero, "stray");
            SetParent(account[0].ID, notecards.ID);      // the root under its own folder, and a stray that now is the only zero parent
            // The viewer's six are not there yet, so the login would add them: under the stray, a wrong tree.
            foreach (InventoryFolderBase viewerFolder in account.Where(f => s_viewerTypes.Contains(f.Type)))
                Execute("DELETE FROM inventoryfolders WHERE folderID = @f", ("@f", viewerFolder.ID.ToString()));
            int before = m_storage.GetAllFolders(owner).Count;

            List<string> warnings = Login(owner);

            // The stray was the only zero-parent folder, so nothing marks the account as damaged: it is left as it is.
            // (The brief's trigger is no zero parent, or more than one.) Folders are added only under a root of type 8.
            Assert.That(m_storage.GetFolderAttributes(account[0].ID).ParentID, Is.EqualTo(notecards.ID));
            Assert.That(m_storage.GetFolderAttributes(stray.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(m_storage.GetAllFolders(owner).Count, Is.EqualTo(before), "nothing was created");
            Assert.That(warnings.Count, Is.EqualTo(1), "one warning:\n" + string.Join("\n", warnings));
            Assert.That(warnings[0], Does.Contain(stray.ID.ToString()));
        }

        [Test]
        public void ARenamedRootIsKeptWhenANestedFolderOfTheRootTypeIsNamedMyInventory()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase root = account[0];
            InventoryFolderBase objects = account.Single(f => f.Type == 6);
            Execute("UPDATE inventoryfolders SET folderName = 'Inventory' WHERE folderID = @f", ("@f", root.ID.ToString()));
            InventoryFolderBase nested = InventorySkeleton.NewFolder(owner, objects.ID, "My Inventory", 8);      // as old archive loads made
            m_storage.CreateFolder(nested);
            InventoryFolderBase stray = Ordinary(m_storage, owner, UUID.Zero, "stray");       // two zero parents: the repair runs

            Login(owner);

            AssertReadableWithRoot(owner, root, 21 + 2);
            Assert.That(m_storage.GetFolderAttributes(nested.ID).ParentID, Is.EqualTo(objects.ID), "the nested folder is where it was");
            Assert.That(m_storage.GetFolderAttributes(objects.ID).ParentID, Is.EqualTo(root.ID), "the real root still holds its folders");
            Assert.That(m_storage.GetFolderAttributes(stray.ID).ParentID, Is.EqualTo(root.ID));
        }

        /// <summary>
        /// Makes every folder insert for this agent fail in the database, which MySqlInventoryStorage now throws for (it used to log and swallow),
        /// as a dropped connection or a lock timeout does.
        /// </summary>
        private static IDisposable FolderInsertsFailFor(UUID owner)
        {
            string trigger = "fail_folder_insert_" + owner.ToString().Replace("-", "");
            Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON inventoryfolders FOR EACH ROW " +
                "IF NEW.agentID = '" + owner + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'blocked by the test'; END IF");
            return new Cleanup(() => Execute("DROP TRIGGER IF EXISTS " + trigger));
        }

        private sealed class Cleanup : IDisposable
        {
            private readonly Action m_action;
            public Cleanup(Action action) { m_action = action; }
            public void Dispose() { m_action(); }
        }

        [Test]
        public void ARootThatCouldNotBeCreatedStopsTheRepairBeforeAnythingIsMovedUnderIt()
        {
            UUID owner = UUID.Random();
            InventoryFolderBase a = Ordinary(m_storage, owner, UUID.Zero, "A");
            InventoryFolderBase b = Ordinary(m_storage, owner, UUID.Zero, "B");

            using (FolderInsertsFailFor(owner))
            {
                Assert.That(() => InventoryAccountMaintenance.PrepareForLogin(m_storage, owner), Throws.TypeOf<InventoryWriteFailedException>());
            }

            Assert.That(m_storage.GetFolderAttributes(a.ID).ParentID, Is.EqualTo(UUID.Zero), "nothing was moved");
            Assert.That(m_storage.GetFolderAttributes(b.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(m_storage.GetAllFolders(owner).Count, Is.EqualTo(2));
        }

        [Test]
        public void AFolderThatCouldNotBeCreatedIsNotReportedAsCreated()
        {
            UUID owner = UUID.Random();
            StoreOldSkeleton(m_storage, owner);
            List<InventoryFolderBase> created = null;
            List<string> warnings;

            // The create throws (brief 36): the login is refused, nothing is reported as created, and what is missing is added by
            // the next login.
            using (FolderInsertsFailFor(owner))
                warnings = CaptureWarnings(() => Assert.That(() => created = InventoryAccountMaintenance.EnsureSystemFolders(m_storage, owner), Throws.TypeOf<InventoryWriteFailedException>()));

            Assert.That(created, Is.Null);
            Assert.That(warnings.Any(w => w.Contains("Created the missing system folder")), Is.False, string.Join("\n", warnings));
            Assert.That(m_storage.GetAllFolders(owner).Count, Is.EqualTo(15));
        }

        [Test]
        public void ARootThatIsNotAZeroParentIsChosenWhenTwoFoldersHaveNoParent()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase objects = account.Single(f => f.Type == 6);
            InventoryFolderBase stray1 = Ordinary(m_storage, owner, UUID.Zero, "stray 1");
            InventoryFolderBase stray2 = Ordinary(m_storage, owner, UUID.Zero, "stray 2");
            SetParent(account[0].ID, objects.ID);

            Login(owner);

            AssertReadableWithRoot(owner, account[0], 21 + 2);
            Assert.That(m_storage.GetFolderAttributes(stray1.ID).ParentID, Is.EqualTo(account[0].ID));
            Assert.That(m_storage.GetFolderAttributes(stray2.ID).ParentID, Is.EqualTo(account[0].ID));
        }

        [Test]
        public void WithNoRootTypeAtAllANewRootIsMadeAndTheZeroParentFoldersGoUnderIt()
        {
            UUID owner = UUID.Random();
            InventoryFolderBase a = Ordinary(m_storage, owner, UUID.Zero, "A");
            InventoryFolderBase aChild = Ordinary(m_storage, owner, a.ID, "A child");
            InventoryFolderBase b = Ordinary(m_storage, owner, UUID.Zero, "B");

            Login(owner);

            List<InventoryFolderBase> skeleton = m_storage.GetInventorySkeleton(owner);
            InventoryFolderBase root = skeleton[0];
            Assert.That(root.Type, Is.EqualTo((short)8));
            Assert.That(root.Name, Is.EqualTo("My Inventory"));
            Assert.That(m_storage.GetFolderAttributes(a.ID).ParentID, Is.EqualTo(root.ID));
            Assert.That(m_storage.GetFolderAttributes(b.ID).ParentID, Is.EqualTo(root.ID));
            Assert.That(m_storage.GetFolderAttributes(aChild.ID).ParentID, Is.EqualTo(a.ID));
            Assert.That(skeleton.Count(f => f.ParentID == root.ID && InventorySkeleton.IsSystemFolderType(f.Type)), Is.EqualTo(6), "the six the viewer looks for, added after the repair");
            Assert.That(m_storage.GetAllFolders(owner).Count, Is.EqualTo(3 + 1 + 6));
        }

        [Test]
        public void AnAccountWithNoFoldersAtAllIsGivenASkeleton()
        {
            UUID owner = UUID.Random();

            Login(owner);

            Assert.That(m_storage.GetInventorySkeleton(owner).Count, Is.EqualTo(21));
        }

        [Test]
        public void SeveralFoldersOfTheRootTypeChooseTheOneNamedMyInventoryThenTheOneWithTheMostFolders()
        {
            // Named: "My Inventory" wins over a larger tree called something else.
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            InventoryFolderBase bigOther = InventorySkeleton.NewFolder(owner, account[0].ID, "Old inventory", 8);
            m_storage.CreateFolder(bigOther);
            for (int i = 0; i < 30; i++) Ordinary(m_storage, owner, bigOther.ID, "f" + i);
            SetParent(account[0].ID, bigOther.ID);      // the real one under the other: a cycle-free "no zero parent" state
            SetParent(bigOther.ID, account[0].ID);      // ... and that under the real one: now there is none

            Login(owner);
            Assert.That(m_storage.GetInventorySkeleton(owner)[0].ID, Is.EqualTo(account[0].ID), "named My Inventory");
            Assert.That(m_storage.GetFolderAttributes(bigOther.ID).ParentID, Is.EqualTo(account[0].ID), "the other is an ordinary folder now, with its contents");

            // Both named alike: the one with the most descendants.
            UUID owner2 = UUID.Random();
            InventoryFolderBase small = InventorySkeleton.NewFolder(owner2, account[0].ID, "My Inventory", 8);
            InventoryFolderBase large = InventorySkeleton.NewFolder(owner2, account[0].ID, "My Inventory", 8);
            m_storage.CreateFolder(small);
            m_storage.CreateFolder(large);
            Ordinary(m_storage, owner2, small.ID, "s1");
            for (int i = 0; i < 5; i++) Ordinary(m_storage, owner2, large.ID, "l" + i);
            SetParent(small.ID, "00000000-0000-0000-0000-0000000000aa");
            SetParent(large.ID, "00000000-0000-0000-0000-0000000000bb");

            Login(owner2);
            Assert.That(m_storage.GetInventorySkeleton(owner2)[0].ID, Is.EqualTo(large.ID), "the one with the most descendants");
        }

        [Test]
        public void AnAccountWithExactlyOneRootIsNotTouchedAndLogsNothing()
        {
            List<InventoryFolderBase> account = NewAccount(out UUID owner);
            string before = Snapshot(m_storage.GetAllFolders(owner));

            List<string> warnings = Login(owner);

            Assert.That(warnings, Is.Empty);
            Assert.That(Snapshot(m_storage.GetAllFolders(owner)), Is.EqualTo(before));
        }

        [Test]
        public void ADatabaseThatCannotBeReadIsAnErrorNotAnAccountWithNoRoot()
        {
            MySqlInventoryStorage broken = new MySqlInventoryStorage(HalcyonDatabase.ServerConnectionString + "Database=no_such_database;");
            Assert.That(() => InventoryAccountMaintenance.EnsureSystemFolders(broken, UUID.Random()), Throws.Exception);
        }
    }
}
