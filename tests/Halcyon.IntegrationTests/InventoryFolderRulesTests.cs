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
using System.Threading;
using InWorldz.Testing;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.Communications;
using OpenSim.Framework.Communications.Cache;
using OpenSim.Region.Framework.Scenes;
using Halcyon.Data.Inventory.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The rules that keep a folder change from damaging an account's inventory (handoff brief 27 item 3), exercised through
    /// the Scene's handlers for the viewer's UDP messages, against MySQL: the rules live in OpenSim.Data.InventoryFolderRules,
    /// applied by CheckedInventoryStorage, and these tests show the handlers reach them. Purges are checked against the
    /// checked storage as well, because the Scene runs them on another thread.
    /// </summary>
    [TestFixture]
    public class InventoryFolderRulesTests
    {
        private const ushort ScenePort = 9311;

        private MySqlInventoryStorage m_storage;
        private InventoryProviders m_selector;
        private Scene m_scene;

        private UUID m_agent;
        private MockClientAPI m_client;
        private Dictionary<short, InventoryFolderBase> m_system;
        private InventoryFolderBase m_root;

        [OneTimeSetUp]
        public void StartScene()
        {
            // The purge handlers queue their work on the LongIO pool, which the simulator starts at boot.
            try { Util.InitThreadPool(Util.PoolSelection.LongIO, 4); }
            catch (InvalidOperationException) { /* already started by an earlier fixture */ }
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            m_selector = new InventoryProviders(m_storage);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(m_selector);
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void NewAccount()
        {
            m_agent = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_agent };
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(m_agent))
                m_storage.CreateFolder(folder);

            UserProfileData profile = new UserProfileData { ID = m_agent, FirstName = "Folder", SurName = "Tester" + m_agent.ToString().Substring(0, 8) };
            ((UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(profile);

            List<InventoryFolderBase> all = m_storage.GetAllFolders(m_agent);
            m_root = all.Single(f => f.ParentID == UUID.Zero);
            m_system = all.Where(f => f.ParentID == m_root.ID).ToDictionary(f => f.Type);
        }

        // ---- helpers ----

        private InventoryFolderBase Stored(UUID folderId) { return m_storage.GetFolderAttributes(folderId); }

        private InventoryFolderBase Objects { get { return m_system[6]; } }
        private InventoryFolderBase Notecards { get { return m_system[7]; } }
        private InventoryFolderBase Trash { get { return m_system[14]; } }

        /// <summary>A folder of the agent's, stored directly.</summary>
        private InventoryFolderBase NewFolder(UUID parent, string name, short type = -1, UUID? owner = null)
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(owner ?? m_agent, parent, name, type);
            m_storage.CreateFolder(folder);
            return folder;
        }

        private static void WaitUntil(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for " + what);
                Thread.Sleep(20);
            }
        }

        /// <summary>The purge handlers run on a pool thread. Nothing observable says "done and refused", so give them time.</summary>
        private static void LetAPurgeFinish() { Thread.Sleep(750); }

        private List<string> CaptureWarnings(Action action)
        {
            Hierarchy hierarchy = (Hierarchy)log4net.LogManager.GetRepository(typeof(InventoryFolderRules).Assembly);
            MemoryAppender appender = new MemoryAppender();
            Level before = hierarchy.Root.Level;
            log4net.Config.BasicConfigurator.Configure(hierarchy, appender);
            hierarchy.Root.Level = Level.All;
            try
            {
                action();
            }
            finally
            {
                hierarchy.Root.RemoveAppender(appender);
                hierarchy.Root.Level = before;
            }
            return appender.GetEvents().Where(e => e.Level >= Level.Warn).Select(e => e.RenderedMessage).ToList();
        }

        // ---- the root ----

        [Test]
        public void TheRootIsNotMovedThroughMoveInventoryFolder()
        {
            m_scene.HandleMoveInventoryFolder(m_client, m_root.ID, Objects.ID);

            Assert.That(Stored(m_root.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(m_storage.GetInventorySkeleton(m_agent).Count, Is.EqualTo(21), "the account can still be read");
        }

        [Test]
        public void TheRootKeepsItsParentAndTypeThroughUpdateInventoryFolderAndStillTakesANewName()
        {
            m_scene.HandleUpdateInventoryFolder(m_client, m_root.ID, 6, "Renamed", Objects.ID);

            InventoryFolderBase root = Stored(m_root.ID);
            Assert.That(root.ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(root.Type, Is.EqualTo((short)8));
            Assert.That(root.Name, Is.EqualTo("Renamed"), "a rename still works when the rest is refused");
            Assert.That(m_storage.GetInventorySkeleton(m_agent).Count, Is.EqualTo(21));
        }

        [Test]
        public void ACreateThatNamesTheRootsIdDoesNotReplaceTheRoot()
        {
            // The store writes a created folder with REPLACE: this message would have made the root a child of Objects.
            m_scene.HandleCreateInventoryFolder(m_client, m_root.ID, 6, "Not the root", Objects.ID);

            InventoryFolderBase root = Stored(m_root.ID);
            Assert.That(root.ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(root.Name, Is.EqualTo("My Inventory"));
            Assert.That(root.Type, Is.EqualTo((short)8));
        }

        [Test]
        public void TheRootIsNeverRemovedOrPurged()
        {
            ICheckedInventoryStorage storage = m_selector.GetCheckedProvider();

            Assert.That(() => storage.PurgeFolder(m_agent, m_root.ID), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("RootRemoval"));
            Assert.That(() => storage.PurgeFolderContents(m_agent, m_root.ID), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("RootRemoval"));
            Assert.That(() => storage.SendFolderToTrash(m_agent, m_root.ID, Trash.ID), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("RootRemoval"));

            m_scene.HandlePurgeInventoryFolder(m_client, m_root.ID);
            m_scene.HandlePurgeInventoryDescendents(m_client, m_root.ID);
            LetAPurgeFinish();
            Assert.That(m_storage.GetInventorySkeleton(m_agent).Count, Is.EqualTo(21));
        }

        // ---- callers of a refused or impossible request (review of brief 27) ----

        [Test]
        public void APurgeOfAFolderThatDoesNotExistOrHangsUnderOneThatDoesNotIsRefusedWithoutAnException()
        {
            InventoryFolderBase orphan = NewFolder(UUID.Random(), "orphan");      // its parent is not in the database

            List<string> warnings = CaptureWarnings(() =>
            {
                m_scene.HandlePurgeInventoryFolder(m_client, UUID.Random());
                m_scene.HandlePurgeInventoryDescendents(m_client, UUID.Random());
                m_scene.HandlePurgeInventoryFolder(m_client, orphan.ID);
                m_scene.HandlePurgeInventoryDescendents(m_client, orphan.ID);
                LetAPurgeFinish();
            });

            Assert.That(warnings.Where(w => w.Contains("threw an exception")), Is.Empty, string.Join("\n", warnings));
            Assert.That(Stored(orphan.ID), Is.Not.Null, "the orphan was not purged");
            Assert.That(m_storage.GetAllFolders(m_agent).Count, Is.EqualTo(22), "the skeleton and the orphan");
        }

        [Test]
        public void GivingAFolderWhenTheRulesRefuseToCreateItFailsInsteadOfMovingItemsIntoNothing()
        {
            // The agent's root was found once by the region, then is gone from the database. The region caches no folder, only
            // IDs (ADR inventory/0002 point 8), so it finds no root now; the items still go nowhere and the call does not throw.
            UUID stranger = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(stranger))
                m_storage.CreateFolder(folder);
            ((UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(
                new UserProfileData { ID = stranger, FirstName = "No", SurName = "Root" + stranger.ToString().Substring(0, 8) });
            Assert.That(m_scene.CommsManager.UserService.GetUserDetails(stranger).FindFolderForType((int)FolderType.Root), Is.Not.Null);
            InventoryAccountTests.Execute("DELETE FROM inventoryfolders WHERE agentID = @a", ("@a", stranger.ToString()));

            string reason = null;
            UUID folder2 = UUID.Random();
            Assert.That(() => folder2 = m_scene.MoveTaskInventoryItems(stranger, "gift", null, new List<UUID>(), out reason), Throws.Nothing);

            Assert.That(folder2, Is.EqualTo(UUID.Zero));
            Assert.That(reason, Is.EqualTo("user"));
        }

        [Test]
        public void TheArchiveLoaderStopsWhenTheRulesRefuseAFolder()
        {
            CachedUserInfo user = m_scene.CommsManager.UserService.GetUserDetails(m_agent);
            OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiveReadRequest request =
                new OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiveReadRequest(user, "/", (System.IO.Stream)null, m_scene.CommsManager);
            // A destination that is not in the agent's inventory: the first folder cannot be created.
            InventoryFolderImpl nowhere = new InventoryFolderImpl { ID = UUID.Random(), Owner = m_agent, Name = "nowhere" };
            Dictionary<string, InventoryFolderImpl> created = new Dictionary<string, InventoryFolderImpl>();
            List<InventoryNodeBase> loaded = new List<InventoryNodeBase>();

            InventoryFolderImpl result = null;
            Assert.That(() => result = request.ReplicateArchivePathToUserInventory("inventory/A__1/B__2/", true, nowhere, created, loaded), Throws.Nothing);

            Assert.That(result, Is.Null);
            Assert.That(loaded, Is.Empty);
            Assert.That(m_storage.GetAllFolders(m_agent).Count, Is.EqualTo(21), "nothing was created");
        }

        // ---- no zero parent ----

        [Test]
        public void NoFolderIsGivenAZeroParentByAMoveOrACreate()
        {
            InventoryFolderBase mine = NewFolder(Objects.ID, "mine");

            m_scene.HandleMoveInventoryFolder(m_client, mine.ID, UUID.Zero);
            Assert.That(Stored(mine.ID).ParentID, Is.EqualTo(Objects.ID));

            UUID created = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, created, 0xFFFF, "rootless", UUID.Zero);
            Assert.That(Stored(created), Is.Null);

            m_scene.HandleUpdateInventoryFolder(m_client, mine.ID, 0xFFFF, "still mine", UUID.Zero);
            Assert.That(Stored(mine.ID).ParentID, Is.EqualTo(Objects.ID));
            Assert.That(Stored(mine.ID).Name, Is.EqualTo("still mine"));
            Assert.That(m_storage.GetTopLevelFolders(m_agent).Count(f => f.ParentID == UUID.Zero), Is.EqualTo(1), "one root");
        }

        // ---- into itself or its own subtree ----

        [Test]
        public void AFolderIsNotMovedIntoItselfOrItsOwnSubtree()
        {
            InventoryFolderBase a = NewFolder(Objects.ID, "A");
            InventoryFolderBase b = NewFolder(a.ID, "B");
            InventoryFolderBase c = NewFolder(b.ID, "C");

            m_scene.HandleMoveInventoryFolder(m_client, a.ID, a.ID);
            m_scene.HandleMoveInventoryFolder(m_client, a.ID, b.ID);
            m_scene.HandleMoveInventoryFolder(m_client, a.ID, c.ID);

            Assert.That(Stored(a.ID).ParentID, Is.EqualTo(Objects.ID));
            Assert.That(Stored(b.ID).ParentID, Is.EqualTo(a.ID));

            // And an ordinary move, to show the handler does move.
            m_scene.HandleMoveInventoryFolder(m_client, a.ID, Notecards.ID);
            Assert.That(Stored(a.ID).ParentID, Is.EqualTo(Notecards.ID));
        }

        // ---- the destination belongs to the same agent ----

        [Test]
        public void ADestinationOrParentOfAnotherAgentOrOneThatDoesNotExistIsRefused()
        {
            UUID other = UUID.Random();
            InventoryFolderBase theirs = NewFolder(UUID.Zero, "Their root", 8, other);
            InventoryFolderBase mine = NewFolder(Objects.ID, "mine");

            m_scene.HandleMoveInventoryFolder(m_client, mine.ID, theirs.ID);
            m_scene.HandleMoveInventoryFolder(m_client, mine.ID, UUID.Random());
            Assert.That(Stored(mine.ID).ParentID, Is.EqualTo(Objects.ID));

            UUID intoTheirs = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, intoTheirs, 0xFFFF, "planted", theirs.ID);
            Assert.That(Stored(intoTheirs), Is.Null, "no folder is created under another agent's folder");

            UUID intoNothing = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, intoNothing, 0xFFFF, "orphan", UUID.Random());
            Assert.That(Stored(intoNothing), Is.Null, "no folder is created under a folder that does not exist");

            // Another agent's folder is not moved, updated or removed by this agent either.
            m_scene.HandleMoveInventoryFolder(m_client, theirs.ID, Objects.ID);
            m_scene.HandleUpdateInventoryFolder(m_client, theirs.ID, 8, "mine now", UUID.Zero);
            Assert.That(Stored(theirs.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(Stored(theirs.ID).Name, Is.EqualTo("Their root"));
        }

        [Test]
        public void AMessageAboutAFolderThatDoesNotExistDoesNothingAndDoesNotThrow()
        {
            UUID nothing = UUID.Random();
            Assert.DoesNotThrow(() => m_scene.HandleUpdateInventoryFolder(m_client, nothing, 0xFFFF, "ghost", Objects.ID));
            Assert.DoesNotThrow(() => m_scene.HandleMoveInventoryFolder(m_client, nothing, Objects.ID));
            Assert.That(Stored(nothing), Is.Null);
        }

        // ---- system folders ----

        [Test]
        public void ASystemFolderIsNotRetypedAndKeepsTheNameChange()
        {
            m_scene.HandleUpdateInventoryFolder(m_client, Notecards.ID, 0xFFFF, "My notes", m_root.ID);

            InventoryFolderBase notecards = Stored(Notecards.ID);
            Assert.That(notecards.Type, Is.EqualTo((short)7));
            Assert.That(notecards.ParentID, Is.EqualTo(m_root.ID));
            Assert.That(notecards.Name, Is.EqualTo("My notes"));
        }

        [Test]
        public void ASystemFolderIsNotMovedOutOfTheRoot()
        {
            m_scene.HandleMoveInventoryFolder(m_client, Notecards.ID, Objects.ID);
            m_scene.HandleMoveInventoryFolder(m_client, Trash.ID, Objects.ID);

            Assert.That(Stored(Notecards.ID).ParentID, Is.EqualTo(m_root.ID));
            Assert.That(Stored(Trash.ID).ParentID, Is.EqualTo(m_root.ID));
        }

        [Test]
        public void ASystemFolderIsNotRemovedOrTrashed()
        {
            ICheckedInventoryStorage storage = m_selector.GetCheckedProvider();

            Assert.That(() => storage.PurgeFolder(m_agent, Notecards.ID), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("SystemFolderRemoval"));
            Assert.That(() => storage.SendFolderToTrash(m_agent, Notecards.ID, Trash.ID), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("SystemFolderRemoval"));

            // The viewer's way of removing a folder, and of emptying the trash by removing the trash itself.
            m_scene.HandlePurgeInventoryFolder(m_client, Trash.ID);
            m_scene.HandlePurgeInventoryFolder(m_client, Notecards.ID);
            LetAPurgeFinish();
            Assert.That(Stored(Trash.ID), Is.Not.Null);
            Assert.That(Stored(Notecards.ID), Is.Not.Null);

            // A list of folders to purge: the system folder is left out, the rest go.
            InventoryFolderBase junk = NewFolder(Trash.ID, "junk");
            storage.PurgeFolders(m_agent, new[] { Notecards.ID, junk.ID });
            Assert.That(Stored(junk.ID), Is.Null);
            Assert.That(Stored(Notecards.ID), Is.Not.Null);
        }

        [Test]
        public void ASecondFolderOfASystemTypeIsNotCreatedMovedOrMadeUnderTheRoot()
        {
            // Created: Clothing (5) under the root again.
            UUID created = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, created, 5, "More clothing", m_root.ID);
            Assert.That(Stored(created), Is.Null);

            // Under another folder it is allowed: only the root has one of each.
            UUID inside = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, inside, 5, "Clothing in Objects", Objects.ID);
            Assert.That(Stored(inside), Is.Not.Null);

            // Moved: that Clothing folder into the root.
            m_scene.HandleMoveInventoryFolder(m_client, inside, m_root.ID);
            Assert.That(Stored(inside).ParentID, Is.EqualTo(Objects.ID));

            // Re-typed: an ordinary folder under the root made a second Trash.
            InventoryFolderBase ordinary = NewFolder(m_root.ID, "ordinary");
            m_scene.HandleUpdateInventoryFolder(m_client, ordinary.ID, 14, "ordinary", m_root.ID);
            Assert.That(Stored(ordinary.ID).Type, Is.EqualTo((short)-1));

            // Ordinary folders move into the root and out of it freely.
            InventoryFolderBase mine = NewFolder(Objects.ID, "mine");
            m_scene.HandleMoveInventoryFolder(m_client, mine.ID, m_root.ID);
            Assert.That(Stored(mine.ID).ParentID, Is.EqualTo(m_root.ID));
        }

        [Test]
        public void AFolderOfTheRootsTypeIsNeverCreated()
        {
            UUID created = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, created, 8, "My Inventory", Objects.ID);
            Assert.That(Stored(created), Is.Null);

            InventoryFolderBase mine = NewFolder(Objects.ID, "mine");
            m_scene.HandleUpdateInventoryFolder(m_client, mine.ID, 8, "mine", Objects.ID);
            Assert.That(Stored(mine.ID).Type, Is.EqualTo((short)-1), "an update does not make a second root either");
        }

        [Test]
        public void OrdinaryFolderWorkStillWorks()
        {
            UUID created = UUID.Random();
            m_scene.HandleCreateInventoryFolder(m_client, created, 0xFFFF, "Mine", Objects.ID);
            Assert.That(Stored(created).Name, Is.EqualTo("Mine"));

            m_scene.HandleUpdateInventoryFolder(m_client, created, 0xFFFF, "Mine, renamed", Objects.ID);
            Assert.That(Stored(created).Name, Is.EqualTo("Mine, renamed"));

            m_scene.HandleMoveInventoryFolder(m_client, created, Notecards.ID);
            Assert.That(Stored(created).ParentID, Is.EqualTo(Notecards.ID));

            // To the trash, and then removed from it.
            m_scene.HandleMoveInventoryFolder(m_client, created, Trash.ID);
            Assert.That(Stored(created).ParentID, Is.EqualTo(Trash.ID));
            m_scene.HandlePurgeInventoryFolder(m_client, created);
            WaitUntil(() => Stored(created) == null, "the folder in the trash to be purged");

            // The trash is emptied by purging its contents, which is allowed.
            InventoryFolderBase junk = NewFolder(Trash.ID, "junk");
            m_scene.HandlePurgeInventoryDescendents(m_client, Trash.ID);
            WaitUntil(() => Stored(junk.ID) == null, "the trash to be emptied");
            Assert.That(Stored(Trash.ID), Is.Not.Null, "the trash itself stays");
        }

        // ---- update: the decision itself ----
        // The MySQL store writes only a folder's name on an update, so the handler tests above cannot tell "refused" from "ignored":
        // these ask the rules, which brief 18's AISv3 service will ask as well.

        private InventoryFolderUpdate Update(InventoryFolderBase folder, int type, UUID parent)
        {
            InventoryFolderBase requested = new InventoryFolderBase(folder.ID, "x", folder.Owner, unchecked((short)type), parent, folder.Version);
            return new InventoryFolderRules(m_storage).CheckUpdate(m_agent, requested);
        }

        [Test]
        public void AnUpdateThatRefusesTheTypeOrParentAppliesTheNameAlone()
        {
            InventoryFolderBase a = NewFolder(Objects.ID, "A");
            InventoryFolderBase b = NewFolder(a.ID, "B");
            InventoryFolderBase ordinaryInRoot = NewFolder(m_root.ID, "ordinary");

            Assert.That(Update(m_root, 8, UUID.Zero).NameOnly, Is.False, "the root, as it is");
            Assert.That(Update(m_root, 8, Objects.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.RootImmutable), "the root's parent");
            Assert.That(Update(m_root, 6, UUID.Zero).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.RootImmutable), "the root's type");

            Assert.That(Update(Notecards, 7, m_root.ID).NameOnly, Is.False, "a system folder, as it is");
            Assert.That(Update(Notecards, 0xFFFF, m_root.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.SystemFolderRetype));
            Assert.That(Update(Notecards, 7, Objects.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.SystemFolderMove));

            Assert.That(Update(a, -1, Notecards.ID).NameOnly, Is.False, "an ordinary move");
            Assert.That(Update(a, -1, b.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.IntoOwnSubtree));
            Assert.That(Update(a, -1, UUID.Zero).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.ZeroParent));
            Assert.That(Update(a, -1, UUID.Random()).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.ParentMissing));
            Assert.That(Update(a, 8, Objects.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.RootTypeCreation));
            Assert.That(Update(ordinaryInRoot, 14, m_root.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.DuplicateSystemFolder));
            Assert.That(Update(a, 14, Objects.ID).NameOnly, Is.False, "a Trash-typed folder is allowed away from the root");
            Assert.That(Update(b, 5, m_root.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.DuplicateSystemFolder),
                "one update that re-types a folder to a system type and moves it under the root would make a second Clothing");
            Assert.That(Update(b, 14, m_root.ID).NameOnlyBecause, Is.EqualTo(InventoryFolderRule.DuplicateSystemFolder));
            Assert.That(Update(b, -1, m_root.ID).NameOnly, Is.False, "an ordinary folder moved to the root");

            InventoryFolderUpdate missing = new InventoryFolderRules(m_storage).CheckUpdate(m_agent, new InventoryFolderBase(UUID.Random(), "x", m_agent, -1, Objects.ID, 1));
            Assert.That(missing.Refused, Is.EqualTo(InventoryFolderRule.FolderMissing));
        }

        [Test]
        public void ARefusedUpdateThroughTheCheckedStorageDropsTheTypeAndParentBeforeTheNameIsSaved()
        {
            InventoryFolderBase notecards = Stored(Notecards.ID);
            notecards.Name = "My notes";
            notecards.Type = -1;
            notecards.ParentID = Objects.ID;

            m_selector.GetCheckedProvider().SaveFolder(m_agent, notecards);

            Assert.That(notecards.Type, Is.EqualTo((short)7));
            Assert.That(notecards.ParentID, Is.EqualTo(m_root.ID));
            Assert.That(Stored(Notecards.ID).Name, Is.EqualTo("My notes"));
        }

        // ---- the log, and the storage that has no root ----

        [Test]
        public void ARefusalIsLoggedAtWarningLevelWithTheAgentTheFolderAndTheRule()
        {
            List<string> warnings = CaptureWarnings(() => m_scene.HandleMoveInventoryFolder(m_client, m_root.ID, Objects.ID));

            string refusal = warnings.FirstOrDefault(w => w.Contains("Refusing"));
            Assert.That(refusal, Is.Not.Null, string.Join("\n", warnings));
            Assert.That(refusal, Does.Contain(m_agent.ToString()).And.Contain(m_root.ID.ToString()).And.Contain("RootImmutable"));
        }

        [Test]
        public void AnAccountWithNoRootIsNullNotANullReferenceException()
        {
            UUID nobody = UUID.Random();
            MysqlStorageImplProbe probe = new MysqlStorageImplProbe();

            Assert.That(probe.RootOf(nobody), Is.Null);
            Assert.That(probe.FolderForType(nobody, 14), Is.Null);
            Assert.That(probe.TopLevelFolderFor(nobody, UUID.Random()), Is.Null);
            Assert.That(m_storage.FindFolderForType(nobody, (AssetType)8), Is.Null);
            Assert.That(m_storage.FindFolderForType(nobody, (AssetType)14), Is.Null);
            Assert.That(() => m_storage.GetInventorySkeleton(nobody), Throws.TypeOf<InventoryStorageException>(), "the skeleton still says there is no root");
        }

        private sealed class MysqlStorageImplProbe
        {
            private readonly global::Halcyon.Data.Inventory.MySQL.MysqlStorageImpl m_impl = new global::Halcyon.Data.Inventory.MySQL.MysqlStorageImpl(HalcyonDatabase.CoreConnectionString);
            public InventoryFolderBase RootOf(UUID user) { return m_impl.getUserRootFolder(user); }
            public InventoryFolderBase FolderForType(UUID user, int type) { return m_impl.findUserFolderForType(user, type); }
            public InventoryFolderBase TopLevelFolderFor(UUID user, UUID folder) { return m_impl.findUserTopLevelFolderFor(user, folder); }
        }

        [Test]
        public void AGivenObjectNotYetRezzedMayHaveItsPermissionsChanged()
        {
            // ADR inventory/0002 point 12: the region no longer refuses a permission change on an object item whose asset
            // still names its previous owner ("until it has been rezzed in-world by you at least once"). Before, this was refused.
            SceneObjectPart part = OpenSim.Region.FrameworkTests.SceneUtil.RandomSOP("given", 1);
            part.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(part);
            AssetBase asset = new AssetBase(UUID.Random(), "given")
            {
                Type = (sbyte)AssetType.Object,
                Data = LibreMetaverse.Utils.StringToBytes(OpenSim.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToOriginalXmlFormat(group, OpenSim.Region.Framework.Interfaces.StopScriptReason.None)),
            };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());

            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                AssetID = asset.FullID, AssetType = (int)AssetType.Object, InvType = (int)InventoryType.Object, Folder = Objects.ID,
                Name = "given", Description = "", CreatorId = part.OwnerID.ToString(),
                BasePermissions = full, CurrentPermissions = full, NextPermissions = full, EveryOnePermissions = 0,
            };
            m_storage.CreateItem(item);

            InventoryItemBase update = m_storage.GetItem(item.ID, UUID.Zero);
            update.NextPermissions = (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move);
            m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update);

            InventoryItemBase stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.NextPermissions & (uint)PermissionMask.Modify, Is.EqualTo(0u), "the next-owner change was stored");
            Assert.That(stored.CurrentPermissions & ScenePermBits.SLAM, Is.Not.EqualTo(0u), "and the slam bit set, so the first rez applies it");
        }

        [Test]
        public void TheRegionsItemUpdateStoresAClearedEveryoneMaskAndTheSlamFlag()
        {
            // Brief 28 item 2: the region's UDP update applies InventoryItemRules. A mask of 0 means none (before, an everyone
            // mask of 0 was read as "no change", so a viewer could not clear it), and the slam flag is stored with the slam
            // bit whatever flags the viewer sent (before, the viewer's flags overwrote the flag the region had just set).
            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                AssetID = UUID.Random(), AssetType = (int)AssetType.Object, InvType = (int)InventoryType.Object, Folder = Objects.ID,
                Name = "everyone", Description = "", CreatorId = m_agent.ToString(),
                BasePermissions = full, CurrentPermissions = full, NextPermissions = full, EveryOnePermissions = (uint)PermissionMask.Copy,
            };
            m_storage.CreateItem(item);

            InventoryItemBase update = m_storage.GetItem(item.ID, UUID.Zero);
            update.EveryOnePermissions = 0;
            update.Flags = 0;
            m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update);

            InventoryItemBase stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.EveryOnePermissions, Is.EqualTo(0u), "a mask of 0 is none");
            Assert.That(stored.CurrentPermissions & ScenePermBits.SLAM, Is.Not.EqualTo(0u), "the slam bit");
            Assert.That(stored.Flags & (uint)InventoryItemFlags.ObjectSlamPerm, Is.Not.EqualTo(0u), "and the slam flag with it");
        }

        /// <summary>Stands in for the asset transaction module: takes the item the region hands it and says it was handled.</summary>
        private sealed class CapturingTransactions : OpenSim.Region.Framework.Interfaces.IAgentAssetTransactions
        {
            public InventoryItemBase Item;

            public bool HandleItemUpdateFromTransaction(IClientAPI remoteClient, UUID transactionID, InventoryItemBase item)
            {
                Item = item;
                return true;
            }

            public void HandleItemCreationFromTransaction(IClientAPI remoteClient, UUID transactionID, UUID folderID, uint callbackID,
                string description, string name, sbyte invType, sbyte type, byte wearableType, uint nextOwnerMask) { }

            public void HandleTaskItemUpdateFromTransaction(IClientAPI remoteClient, SceneObjectPart part, UUID transactionID, TaskInventoryItem item) { }

            public void RemoveAgentAssetTransactions(UUID userID) { }
        }

        [Test]
        public void TheTransactionPathGetsTheItemTheRulesDecided()
        {
            // Review finding 8 of brief 28: a notecard saved over UDP with a transaction is stored by the asset transaction module
            // from the item the region decided (the rules applied), not from the viewer's block.
            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, Folder = Objects.ID,
                Name = "note", Description = "", CreatorId = m_agent.ToString(),
                BasePermissions = full, CurrentPermissions = full, NextPermissions = full, EveryOnePermissions = (uint)PermissionMask.Copy,
            };
            m_storage.CreateItem(item);

            InventoryItemBase update = m_storage.GetItem(item.ID, UUID.Zero);
            update.Name = "note, saved";
            update.EveryOnePermissions = 0;
            update.BasePermissions = 0;                           // a viewer cannot change the base
            update.InvType = (int)InventoryType.Object;           // nor the type

            CapturingTransactions transactions = new CapturingTransactions();
            m_scene.RegisterModuleInterface<OpenSim.Region.Framework.Interfaces.IAgentAssetTransactions>(transactions);
            try
            {
                m_scene.UpdateInventoryItemAsset(m_client, UUID.Random(), item.ID, update);
            }
            finally
            {
                m_scene.UnregisterModuleInterface<OpenSim.Region.Framework.Interfaces.IAgentAssetTransactions>(transactions);
            }

            Assert.That(transactions.Item, Is.Not.Null, "the transaction module was asked");
            Assert.That(transactions.Item.Name, Is.EqualTo("note, saved"));
            Assert.That(transactions.Item.EveryOnePermissions, Is.EqualTo(0u), "a mask of 0 is none");
            Assert.That(transactions.Item.BasePermissions, Is.EqualTo(full), "the base is the stored one");
            Assert.That(transactions.Item.InvType, Is.EqualTo((int)InventoryType.Notecard), "and the type");
        }

        [Test]
        public void TheRegionsItemUpdateSetsTheGroupOnlyToAGroupTheAgentIsIn()
        {
            // The group fields of a viewer's update are checked against the agent's own group membership (the client's
            // IsGroupMember, as the rest of the region asks it); the rest of the update applies, and clearing is allowed.
            UUID mine = UUID.Random();
            UUID notMine = UUID.Random();
            m_client.MemberOfGroups = new HashSet<UUID> { mine };

            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, Folder = Notecards.ID,
                Name = "grouped", Description = "", CreatorId = m_agent.ToString(),
                BasePermissions = full, CurrentPermissions = full, NextPermissions = full, EveryOnePermissions = 0,
            };
            m_storage.CreateItem(item);

            InventoryItemBase update = m_storage.GetItem(item.ID, UUID.Zero);
            update.GroupID = mine;
            update.GroupOwned = true;
            m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update);
            InventoryItemBase stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.GroupID, Is.EqualTo(mine), "a group the agent is in");
            Assert.That(stored.GroupOwned, Is.True, "and the flag for it");

            update = m_storage.GetItem(item.ID, UUID.Zero);
            update.Name = "renamed";
            update.GroupID = notMine;
            m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update);
            stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.Name, Is.EqualTo("renamed"), "the rest of the update applies");
            Assert.That(stored.GroupID, Is.EqualTo(mine), "a group the agent is not in is not set");
            Assert.That(stored.GroupOwned, Is.True, "and the stored flag stays with the stored group");

            update = m_storage.GetItem(item.ID, UUID.Zero);
            update.GroupID = UUID.Zero;
            update.GroupOwned = false;
            m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update);
            stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.GroupID, Is.EqualTo(UUID.Zero), "clearing is always allowed");
            Assert.That(stored.GroupOwned, Is.False);
        }

        [Test]
        public void TheGroupsStorageMakesItsOwnRootAndAnAccountsDoesNot()
        {
            UUID group = UUID.Random();
            InventoryFolderBase groupRoot = new InventoryFolderBase { ID = UUID.Random(), Owner = group, Type = 8, ParentID = UUID.Zero, Name = "Group root" };
            m_selector.GetGroupsProvider().CreateFolder(group, groupRoot);
            Assert.That(Stored(groupRoot.ID), Is.Not.Null);

            InventoryFolderBase second = new InventoryFolderBase { ID = UUID.Random(), Owner = m_agent, Type = 8, ParentID = UUID.Zero, Name = "Second root" };
            Assert.That(() => m_selector.GetCheckedProvider().CreateFolder(m_agent, second), Throws.TypeOf<InventoryRuleException>());
            Assert.That(Stored(second.ID), Is.Null);
        }
    }
}
