using System.Linq;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// Inventory handlers that take an agent ID from the viewer's request must not believe it (handoff brief 29).
    /// </summary>
    [TestFixture]
    public class CrossAgentInventoryTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9157, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ANewScriptInAPrimIsOwnedAndCreatedByTheAgentWhoMadeItWhateverTheRezScriptPacketNames()
        {
            UUID agent = UUID.Random();
            UUID someoneElse = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);

            // What HandleRezScript builds from the packet: a new script (item ID zero) in the prim (the folder ID is the prim),
            // naming another agent as its owner and creator.
            InventoryItemBase forged = new InventoryItemBase
            {
                ID = UUID.Zero,
                Folder = part.UUID,
                Owner = someoneElse,
                CreatorId = someoneElse.ToString(),
                BasePermissions = (uint)PermissionMask.All,
                CurrentPermissions = (uint)PermissionMask.All,
                NextPermissions = (uint)PermissionMask.All,
                AssetType = (int)AssetType.LSLText,
                InvType = (int)InventoryType.LSL,
                Name = "forged script",
                Description = "",
            };

            m_scene.RezScript(new MockClientAPI { AgentId = agent }, forged, UUID.Zero, part.LocalId);

            TaskInventoryItem script = part.TaskInventory.Values.SingleOrDefault(i => i.Name == "forged script");
            Assert.That(script, Is.Not.Null, "The script was not added to the prim.");
            Assert.That(script.OwnerID, Is.EqualTo(part.OwnerID), "The script is owned by the agent the packet named.");
            Assert.That(script.CreatorID, Is.EqualTo(agent), "The script was created by the agent the packet named.");
        }
    }
}
