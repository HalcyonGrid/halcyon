using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What <c>llGetPrimitiveParams([PRIM_TYPE])</c> answers for a sculpt or a mesh is what <c>llSetPrimitiveParams</c> takes back (handoff brief 123 item B1b): the type, mesh (5) included, and the read-only
    /// animated mesh flag (<c>PRIM_SCULPT_FLAG_ANIMESH</c>, 32) that a read adds and a write must neither store in the sculpt type nor turn on or off. Found by the check of what <c>docs/lsl-coverage.md</c> said of
    /// "letting a mesh type through", which the code did not do: a mesh read as 5 (37 when animated) was stored as a sphere sculpt.
    /// </summary>
    [TestFixture]
    public class LslSculptTypeRoundTripTests : LslGapFixture
    {
        private const int Mesh = 5;
        private const int AnimeshFlag = 32;

        private SceneObjectPart Prim(int sculptType, bool animated, UUID? texture = null, bool sculpt = true)
        {
            SceneObjectPart host = Host();
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Shape.PCode = (byte)PCode.Prim;
            host.OwnerMask = (uint)PermissionMask.All;   // a full-permission prim: a read gives the texture or mesh id and not the zero key
            host.Shape.SculptEntry = sculpt;
            host.Shape.SculptType = (byte)sculptType;
            host.Shape.SculptTexture = texture ?? UUID.Random();
            host.Shape.ExtendedMeshFlags = animated ? 1u : 0u;
            return host;
        }

        private System.Collections.Generic.List<object> ReadThenWriteBack(SceneObjectPart host)
        {
            Interpreter i = Run(host, "list before; list after; default { state_entry() { before = llGetPrimitiveParams([PRIM_TYPE]); llSetPrimitiveParams([PRIM_TYPE] + before); after = llGetPrimitiveParams([PRIM_TYPE]); } }");
            return new System.Collections.Generic.List<object> { i.ScriptState.Globals[0], i.ScriptState.Globals[1] };
        }

        private static string Show(object list)
        {
            return string.Join(",", ((Halcyon.Phlox.Types.LSLList)list).Data.Select(o => o.ToString()));
        }

        [Test]
        public void AnAnimatedMeshReadAs37IsWrittenBackAsAMeshThatStaysAnimated()
        {
            UUID mesh = UUID.Random();
            SceneObjectPart host = Prim(Mesh, animated: true, mesh);

            var lists = ReadThenWriteBack(host);

            Assert.That(Show(lists[0]), Is.EqualTo("7," + mesh + ",37"), "the read: the sculpt shape, the mesh asset, mesh and the animesh flag");
            Assert.That(host.Shape.SculptType, Is.EqualTo((byte)Mesh), "the type is stored as a mesh and the read-only flag is not stored in it");
            Assert.That(host.Shape.AnimatedMeshEnabled, Is.True, "a write does not turn the animation off");
            Assert.That(host.Shape.SculptTexture, Is.EqualTo(mesh));
            Assert.That(Show(lists[1]), Is.EqualTo(Show(lists[0])), "what was read is what is read again");
        }

        [Test]
        public void AMeshThatIsNotAnimatedReadAs5IsWrittenBackAsAMesh()
        {
            UUID mesh = UUID.Random();
            SceneObjectPart host = Prim(Mesh, animated: false, mesh);

            var lists = ReadThenWriteBack(host);

            Assert.That(Show(lists[0]), Is.EqualTo("7," + mesh + ",5"));
            Assert.That(host.Shape.SculptType, Is.EqualTo((byte)Mesh));
            Assert.That(Show(lists[1]), Is.EqualTo(Show(lists[0])));
        }

        [Test]
        public void TheFlagIsReadOnlyAWriteOf37OnAMeshThatIsNotAnimatedDoesNotAnimateIt()
        {
            SceneObjectPart host = Prim(Mesh, animated: false);
            UUID mesh = host.Shape.SculptTexture;

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_TYPE, PRIM_TYPE_SCULPT, \"" + mesh + "\", PRIM_SCULPT_TYPE_MESH | PRIM_SCULPT_FLAG_ANIMESH]); } }");

            Assert.That(host.Shape.SculptType, Is.EqualTo((byte)Mesh));
            Assert.That(host.Shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void ASculptThatIsNotAMeshIsWrittenBackAsItWasIncludingItsMirrorAndInvertFlags()
        {
            foreach (int type in new[] { 1, 2, 3, 4, 1 | 64, 4 | 128, 3 | 64 | 128 })
            {
                UUID map = UUID.Random();
                SceneObjectPart host = Prim(type, animated: false, map);

                var lists = ReadThenWriteBack(host);

                Assert.That(Show(lists[0]), Is.EqualTo("7," + map + "," + type), "type " + type);
                Assert.That(host.Shape.SculptType, Is.EqualTo((byte)type), "type " + type);
                Assert.That(Show(lists[1]), Is.EqualTo(Show(lists[0])), "type " + type);
            }
        }

        [Test]
        public void AMeshInThePrimsInventoryIsReadByNameAndFoundByName()
        {
            UUID shown = UUID.Random();
            UUID other = UUID.Random();
            SceneObjectPart host = Prim(Mesh, animated: true, shown);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "the mesh", Type = (int)AssetType.Mesh, InvType = (int)InventoryType.Mesh, AssetID = shown }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "the other mesh", Type = (int)AssetType.Mesh, InvType = (int)InventoryType.Mesh, AssetID = other }, false, false);
            Assert.That(Show(Run(host, "list r; default { state_entry() { r = llGetPrimitiveParams([PRIM_TYPE]); } }").ScriptState.Globals[0]), Is.EqualTo("7,the mesh,37"), "the read gives the item's name");

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_TYPE, PRIM_TYPE_SCULPT, \"the other mesh\", 37]); } }");

            Assert.That(host.Shape.SculptTexture, Is.EqualTo(other), "a mesh item is found by its name, as a texture is");
            Assert.That(host.Shape.SculptType, Is.EqualTo((byte)Mesh));
            Assert.That(host.Shape.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void ATypeThatIsNotAMeshIsNotMadeOneByAScript()
        {
            // as a viewer's edit cannot (SceneObjectPart.UpdateExtraParam: it would bypass the mesh uploader): the type is read as before, a sphere sculpt
            SceneObjectPart host = Prim(1, animated: false);
            UUID map = host.Shape.SculptTexture;

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_TYPE, PRIM_TYPE_SCULPT, \"" + map + "\", PRIM_SCULPT_TYPE_MESH]); } }");

            Assert.That(host.Shape.SculptType, Is.EqualTo((byte)1));
            Assert.That(host.Shape.AnimatedMeshEnabled, Is.False);
        }
    }
}
