using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetNotecardLine</c> and <c>llGetNumberOfNotecardLines</c> take the key of a notecard asset in place of a name (HalcyonGrid/halcyon#67, handoff brief 123 item B10): the wiki says the argument is "a UUID of a
    /// notecard", the notecard asset, with no permission rule of its own. The dataserver reply is read from the posted event of the engine mock, with the notecard held by the engine (<c>NotecardCache</c>), as the
    /// call finds it when a script has read it before.
    /// </summary>
    [TestFixture]
    public class LslNotecardByKeyTests : LslGapFixture
    {
        private SceneObjectPart host;

        [SetUp]
        public void SetUpHost()
        {
            host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
        }

        private static byte[] Notecard(string text)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        /// <summary>A held notecard asset that the prim's inventory does not name at all, so only its key finds it.</summary>
        private UUID HeldAsset(string text)
        {
            UUID asset = UUID.Random();
            NotecardCache.Cache(asset, Notecard(text));
            return asset;
        }

        private string[] DataserverReplies()
        {
            return Engine.PostedObjectEvents.Where(e => e.LocalId == host.LocalId && e.Event.EventName == "dataserver").Select(e => (string)e.Event.Params[1]).ToArray();
        }

        [Test]
        public void ALineIsReadByTheKeyOfTheNotecardAssetAndTheAnswerIsTheDataserverEvent()
        {
            UUID asset = HeldAsset("first\nsecond");
            LSLSystemAPI api = ApiFor(host);

            string request = api.llGetNotecardLine(asset.ToString(), 1);

            Assert.That(UUID.TryParse(request, out UUID id) && id != UUID.Zero, Is.True, "a request key, not the null key");
            Assert.That(DataserverReplies(), Is.EqualTo(new[] { "second" }));
            Engine.PostedObjectEvents.Clear();
            api.llGetNotecardLine(asset.ToString(), 0);
            Assert.That(DataserverReplies(), Is.EqualTo(new[] { "first" }));
        }

        [Test]
        public void ALinePastTheEndIsEofByKeyAsItIsByName()
        {
            UUID asset = HeldAsset("only");
            ApiFor(host).llGetNotecardLine(asset.ToString(), 5);
            Assert.That(DataserverReplies(), Is.EqualTo(new[] { "\n\n\n" }), "EOF, the wiki's end-of-notecard answer");
        }

        [Test]
        public void ByKeyAndByNameAnswerAlike()
        {
            UUID asset = HeldAsset("one\ntwo\nthree");
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "book", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset,
            }, false, false);
            LSLSystemAPI api = ApiFor(host);

            api.llGetNotecardLine("book", 2);
            api.llGetNotecardLine(asset.ToString(), 2);
            api.llGetNumberOfNotecardLines("book");
            api.llGetNumberOfNotecardLines(asset.ToString());

            Assert.That(DataserverReplies(), Is.EqualTo(new[] { "three", "three", "3", "3" }));
        }

        [Test]
        public void ANameThatIsNeitherAnInventoryNotecardNorAKeyIsAnErrorAndTheNullKey()
        {
            string request = ApiFor(host).llGetNotecardLine("no such card", 0);
            Assert.That(request, Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(DataserverReplies(), Is.Empty);
        }
    }
}
