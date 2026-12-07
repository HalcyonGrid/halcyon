using System;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetInventoryAcquireTime</c> (handoff brief 123 item B1b, ADR scripting/0005, function table 626): the time an item came to this prim as <c>YYYY-MM-DDThh:mm:ssZ</c> in UTC, as Second Life
    /// documents; an item with no recorded time answers its creation date; a missing item is an error on the debug channel and an empty string; no delay.
    /// </summary>
    [TestFixture]
    public class LslInventoryAcquireTimeTests : LslGapFixture
    {
        private SceneObjectPart HostWith(string name, uint acquired, uint created = 1_000_000_000)
        {
            SceneObjectPart host = Host();
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), CreationDate = created, AcquiredDate = acquired,
            };
            host.Inventory.RestoreSingleInventoryItem(item);
            item.ParentPartID = host.UUID;
            return host;
        }

        private string Ask(SceneObjectPart host, string name)
        {
            return (string)Run(host, "string s; default { state_entry() { s = llGetInventoryAcquireTime(\"" + name + "\"); } }").ScriptState.Globals[0];
        }

        [Test]
        public void TheCallCompilesWithItsSignature()
        {
            Assert.That(Compiles("default { state_entry() { string s = llGetInventoryAcquireTime(\"x\"); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { string s = llGetInventoryAcquireTime(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { string s = llGetInventoryAcquireTime(1); } }"), Is.False, "a string");
            Assert.That(Compiles("default { state_entry() { integer s = llGetInventoryAcquireTime(\"x\"); } }"), Is.False, "it answers a string");
        }

        [Test]
        public void TheAnswerIsTheTimeTheItemCameInIso8601UtcToTheSecond()
        {
            SceneObjectPart host = HostWith("note", 1_800_000_123);

            Assert.That(Ask(host, "note"), Is.EqualTo("2027-01-15T08:02:03Z"));
        }

        [Test]
        public void TheAnswerIsTheTimeTheItemCameAndNotItsCreationDate()
        {
            SceneObjectPart host = HostWith("note", 1_800_000_123, created: 1_000_000_000);

            Assert.That(Ask(host, "note"), Is.Not.EqualTo("2001-09-09T01:46:40Z"));
        }

        [Test]
        public void AnItemWithNoRecordedTimeAnswersItsCreationDate()
        {
            SceneObjectPart host = HostWith("old", 0, created: 1_000_000_000);

            Assert.That(Ask(host, "old"), Is.EqualTo("2001-09-09T01:46:40Z"), "stored before 10.1, or last saved by a region of 10.0.x");
        }

        [Test]
        public void AnItemWithNeitherTimeAnswersTheEpoch()
        {
            SceneObjectPart host = HostWith("blank", 0, created: 0);

            Assert.That(Ask(host, "blank"), Is.EqualTo("1970-01-01T00:00:00Z"));
        }

        [Test]
        public void ANewItemAnswersAboutNow()
        {
            SceneObjectPart host = Host();
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "fresh", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(), CreationDate = 1_000_000_000 }, false, false);

            string answer = Ask(host, "fresh");

            Assert.That(answer, Does.Match(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$"));
            Assert.That((DateTime.UtcNow - DateTime.Parse(answer, null, System.Globalization.DateTimeStyles.AdjustToUniversal)).TotalSeconds, Is.InRange(-2.0, 5.0));
        }

        [Test]
        public void TheAnswersSortAsTheTimesDo()
        {
            SceneObjectPart host = HostWith("a", 1_800_000_123);
            host.Inventory.RestoreSingleInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "b", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AcquiredDate = 1_800_000_124, ParentPartID = host.UUID });

            Assert.That(string.CompareOrdinal(Ask(host, "a"), Ask(host, "b")), Is.LessThan(0));
        }

        [Test]
        public void AMissingItemShoutsOnTheDebugChannelAndAnswersAnEmptyString()
        {
            SceneObjectPart host = HostWith("note", 1_800_000_123);

            Assert.That(Ask(host, "nothing"), Is.EqualTo(string.Empty));
            Assert.That(Say.Debug, Has.Some.Contains("nothing"), "the error names the item the script asked for");
            Assert.That(Say.Debug.Count, Is.EqualTo(1));
        }

        [Test]
        public void ThereIsNoDelayAndTheAnswerIsTheSameWhenAskedAgain()
        {
            SceneObjectPart host = HostWith("note", 1_800_000_123);

            string first = Ask(host, "note");
            string second = Ask(host, "note");

            Assert.That(second, Is.EqualTo(first));
            Assert.That(Delays, Is.Empty, "no forced delay");
        }
    }
}
