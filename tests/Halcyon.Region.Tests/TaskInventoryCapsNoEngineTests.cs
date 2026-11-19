using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <c>RequestTaskInventory</c> of a prim that holds a script, in a region with no script engine (one a test or an operator has switched off). The region's module lookup answers a list with one empty entry when there
    /// is no such module, and the capability asked that entry whether the scripts ran: the answer was a server error and the viewer's Contents tab stayed empty. It is answered without the "running" state, as the
    /// capability says it is when there is no engine.
    /// </summary>
    [TestFixture]
    public class TaskInventoryCapsNoEngineTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static TaskInventoryItem Item(SceneObjectPart part, string name, AssetType type, InventoryType invType)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)type, InvType = (int)invType,
                OwnerID = part.OwnerID, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
        }

        [Test]
        public void APrimWithAScriptIsDescribedWithoutARunningStateWhenTheRegionHasNoScriptEngine()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, UUID.Random(), "no engine");
            try
            {
                SceneObjectPart part = SceneUtil.RandomSOP("box", 1);
                scene.AddNewSceneObject(new SceneObjectGroup(part), false);
                part.Inventory.AddInventoryItem(Item(part, "a script", AssetType.LSLText, InventoryType.LSL), false, false);
                part.Inventory.AddInventoryItem(Item(part, "a note", AssetType.Notecard, InventoryType.Notecard), false, false);

                var caps = new TaskInventoryCapsModule.TaskInventoryCaps(scene, part.OwnerID);
                Assert.That(caps.Describe(part.UUID, null, out OSDMap reply), Is.EqualTo(TaskInventoryCapsModule.TaskInventoryStatus.Ok));

                OSDArray contents = (OSDArray)reply["contents"];
                Assert.That(contents.Count, Is.EqualTo(2));
                foreach (OSDMap item in contents)
                    Assert.That(item.ContainsKey("running"), Is.False, item["name"].AsString() + ": no engine, no running state");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
