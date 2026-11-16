using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// A prim's inventory is changed from the viewer's thread, from scripts and, when a script unloads, from the script
    /// engine's scheduler thread (HalcyonGrid/halcyon#126). One of those threads enumerating the items while another changed
    /// them threw "Collection was modified", which the script engine counted as a bug in itself and shut every script in the
    /// region down.
    /// </summary>
    [TestFixture]
    public class PrimInventoryConcurrencyTests
    {
        private static TaskInventoryItem Note(string name)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
        }

        [Test]
        public void ChangingTheItemsOnTwoThreadsNeverFaultsAnEnumeration()
        {
            SceneObjectPart part = SceneUtil.RandomSOP("busy", 1);
            new SceneObjectGroup(part);
            for (int i = 0; i < 40; i++)
                part.Inventory.AddInventoryItem(Note("seed " + i), false, false);

            var failures = new List<Exception>();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));

            Task Worker(string who) => Task.Run(() =>
            {
                try
                {
                    int n = 0;
                    while (!stop.IsCancellationRequested)
                    {
                        TaskInventoryItem item = Note(who + " " + n++);
                        part.Inventory.AddInventoryItem(item, false, false);   // counts the scripts after adding
                        part.Inventory.RemoveInventoryItem(item.ItemID);       // removes, then counts the scripts
                    }
                }
                catch (Exception e)
                {
                    lock (failures) failures.Add(e);
                    stop.Cancel();
                }
            });

            Task[] workers = { Worker("a"), Worker("b"), Worker("c") };
            Assert.That(Task.WaitAll(workers, TimeSpan.FromSeconds(30)), Is.True, "the workers hung");

            Assert.That(failures, Is.Empty, failures.Count > 0 ? failures[0].ToString() : "");
        }
    }
}
