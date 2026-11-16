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
using System.Threading.Tasks;
using Halcyon.Data.Inventory.MySQL;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Several writers of one account moving items between the same two folders in opposite directions, through separate
    /// storage objects (a region and each copy of the inventory service are separate processes, each with its own): the
    /// two folders' rows are locked in the order the moves meet them, so MySQL can see a deadlock and roll back one
    /// transaction, all of it (docs/inventory/scaling.md). The connection layer used to run the statement that waited
    /// again, outside the rolled-back transaction: the version increments were committed and the move was lost. A deadlock
    /// is the database's way of saying "again", so the storage now runs the whole write again, and no move is lost.
    /// </summary>
    [TestFixture]
    public class InventoryConcurrentMoveTests
    {
        private UUID m_agent;
        private InventoryFolderBase m_a, m_b;

        [SetUp]
        public void NewAccount()
        {
            m_agent = UUID.Random();
            MySqlInventoryStorage setup = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(m_agent))
                setup.CreateFolder(folder);

            InventoryFolderBase root = setup.GetAllFolders(m_agent).Single(f => f.ParentID == UUID.Zero);
            m_a = InventorySkeleton.NewFolder(m_agent, root.ID, "A", -1);
            m_b = InventorySkeleton.NewFolder(m_agent, root.ID, "B", -1);
            setup.CreateFolder(m_a);
            setup.CreateFolder(m_b);
        }

        private static InventoryItemBase NewItem(UUID agent, UUID folder)
        {
            return new InventoryItemBase
            {
                ID = UUID.Random(),
                AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                Folder = folder,
                Owner = agent,
                CreatorId = agent.ToString(),
                Name = "note",
                Description = String.Empty,
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
                NextPermissions = 0x7fffffff,
            };
        }

        [Test]
        public void ItemsMovedBetweenTwoFoldersInOppositeDirectionsAreAllMovedAndEveryMoveCountsOnce()
        {
            const int perDirection = 40;
            MySqlInventoryStorage seed = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            List<InventoryItemBase> inA = Enumerable.Range(0, perDirection).Select(_ => NewItem(m_agent, m_a.ID)).ToList();
            List<InventoryItemBase> inB = Enumerable.Range(0, perDirection).Select(_ => NewItem(m_agent, m_b.ID)).ToList();
            foreach (InventoryItemBase item in inA.Concat(inB))
                seed.CreateItem(item);

            int versionA = seed.GetFolderAttributes(m_a.ID).Version;
            int versionB = seed.GetFolderAttributes(m_b.ID).Version;

            // Four independent storage objects, each with its own connections, two moving A to B and two moving B to A.
            MySqlInventoryStorage[] writers = Enumerable.Range(0, 4).Select(_ => new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)).ToArray();
            int failures = 0;

            Parallel.For(0, perDirection * 2, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                bool toB = i % 2 == 0;
                InventoryItemBase item = toB ? inA[i / 2] : inB[i / 2];
                MySqlInventoryStorage writer = writers[(i / 2) % 2 + (toB ? 0 : 2)];
                IReadOnlyDictionary<UUID, int> raised = writer.MoveItem(item, toB ? m_b : m_a);
                if (raised.Count != 2)
                    System.Threading.Interlocked.Increment(ref failures);
            });

            Assert.That(failures, Is.EqualTo(0), "every move answers with the new version of both folders (none was swallowed as a failed write)");
            Assert.That(seed.GetItemsInFolders(new[] { m_a.ID }).Count, Is.EqualTo(perDirection));
            Assert.That(seed.GetItemsInFolders(new[] { m_b.ID }).Count, Is.EqualTo(perDirection));
            Assert.That(seed.GetFolderAttributes(m_a.ID).Version, Is.EqualTo(versionA + perDirection * 2), "each move raises each of its two folders once");
            Assert.That(seed.GetFolderAttributes(m_b.ID).Version, Is.EqualTo(versionB + perDirection * 2));
        }

        [Test]
        public void FoldersMovedBetweenTwoParentsInOppositeDirectionsAreAllMovedAndEveryMoveCountsOnce()
        {
            const int perDirection = 25;
            MySqlInventoryStorage seed = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            List<InventoryFolderBase> inA = Enumerable.Range(0, perDirection).Select(i => InventorySkeleton.NewFolder(m_agent, m_a.ID, "a" + i, -1)).ToList();
            List<InventoryFolderBase> inB = Enumerable.Range(0, perDirection).Select(i => InventorySkeleton.NewFolder(m_agent, m_b.ID, "b" + i, -1)).ToList();
            foreach (InventoryFolderBase folder in inA.Concat(inB))
                seed.CreateFolder(folder);

            int versionA = seed.GetFolderAttributes(m_a.ID).Version;
            int versionB = seed.GetFolderAttributes(m_b.ID).Version;

            MySqlInventoryStorage[] writers = Enumerable.Range(0, 4).Select(_ => new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)).ToArray();
            int failures = 0;

            Parallel.For(0, perDirection * 2, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                bool toB = i % 2 == 0;
                InventoryFolderBase folder = toB ? inA[i / 2] : inB[i / 2];
                MySqlInventoryStorage writer = writers[(i / 2) % 2 + (toB ? 0 : 2)];
                IReadOnlyDictionary<UUID, int> raised = writer.MoveFolder(folder, toB ? m_b.ID : m_a.ID);
                if (raised.Count != 2)
                    System.Threading.Interlocked.Increment(ref failures);
            });

            Assert.That(failures, Is.EqualTo(0));
            List<InventoryFolderBase> all = seed.GetAllFolders(m_agent);
            Assert.That(all.Count(f => f.ParentID == m_a.ID), Is.EqualTo(perDirection));
            Assert.That(all.Count(f => f.ParentID == m_b.ID), Is.EqualTo(perDirection));
            Assert.That(inA.All(f => all.Single(x => x.ID == f.ID).ParentID == m_b.ID), Is.True);
            Assert.That(inB.All(f => all.Single(x => x.ID == f.ID).ParentID == m_a.ID), Is.True);
            Assert.That(seed.GetFolderAttributes(m_a.ID).Version, Is.EqualTo(versionA + perDirection * 2));
            Assert.That(seed.GetFolderAttributes(m_b.ID).Version, Is.EqualTo(versionB + perDirection * 2));
        }
    }
}
