using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>Brief 89 item 2: the result of an archive load says what was left out for the copy permission and what already existed (additive: the old fields are as they were).</summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        [Test]
        public async Task AnArchiveLoadResultCountsTheObjectsLeftOutForTheCopyPermissionAndAllowReassignLoadsThem()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            UUID owner = UUID.Random();
            ((Halcyon.Testing.TestCommunicationsManager)scene.CommsManager).Profiles.Set(owner, 0);   // a load that reassigns owners looks each one up
            AddCopyable(scene, owner, "ordinary");
            SceneObjectPart noCopy = new SceneObjectPart(owner, PrimitiveBaseShape.CreateSphere(), new Vector3(40, 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = "holds a no-copy item" };
            scene.AddNewSceneObject(new SceneObjectGroup(noCopy), false);
            noCopy.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "a no-copy note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, OwnerID = owner, CreatorID = owner,
                BasePermissions = (uint)(PermissionMask.Modify | PermissionMask.Transfer), CurrentPermissions = (uint)(PermissionMask.Modify | PermissionMask.Transfer),
                EveryonePermissions = 0, NextPermissions = (uint)(PermissionMask.Modify | PermissionMask.Transfer),
            }, false, false);
            (_, JsonElement save) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "two.oar", storeAssets = false });
            await WaitForJob(r.F, r.Admin, save);
            scene.DeleteAllSceneObjects();

            (HttpStatusCode accepted, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "two.oar", confirm = "load" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement without = (await WaitForJob(r.F, r.Admin, job)).GetProperty("result");
            Assert.That(new[] { "objectsInArchive", "objectsLoaded", "objectsSkippedNoCopy", "objectsAlreadyExisted" }.Select(n => without.GetProperty(n).GetInt32()), Is.EqualTo(new[] { 2, 1, 1, 0 }));
            Assert.That(without.GetProperty("assetsRestored").GetInt32() + without.GetProperty("assetsFailed").GetInt32(), Is.EqualTo(0), "the fields that were there are still there");
            Assert.That(ObjectCount(scene), Is.EqualTo(1), "the no-copy object is out");

            (_, JsonElement second) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "two.oar", confirm = "load", allowReassign = true });
            JsonElement with = (await WaitForJob(r.F, r.Admin, second)).GetProperty("result");
            Assert.That(new[] { "objectsInArchive", "objectsLoaded", "objectsSkippedNoCopy", "objectsAlreadyExisted" }.Select(n => with.GetProperty(n).GetInt32()), Is.EqualTo(new[] { 2, 2, 0, 0 }));
            Assert.That(ObjectCount(scene), Is.EqualTo(2), "allowReassign puts the no-copy object in");
        }
    }
}
