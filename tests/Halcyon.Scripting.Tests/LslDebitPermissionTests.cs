using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>PERMISSION_DEBIT</c> can only be granted by the object's owner (handoff brief 105 batch S1-11, SECURITY, finding of the independent review). A script may ask any avatar for any permission, and the
    /// answer a viewer sends was stored as it came, asked for or not. A script of a vendor's copy could ask the vendor's friend for the debit permission, and what the friend granted was a grant on the buyer's
    /// object: refused while the region ran (the payment-time check), and read back as the buyer's own after a restart, when the store keeps one bit and no granter (<c>TaskItemDebitStoreTests</c>). Now the
    /// request, the answer and the store each refuse it, and the payment-time check stays as the last of the four.
    /// </summary>
    [TestFixture]
    public class LslDebitPermissionTests : LslGapFixture
    {
        private const int Debit = ScriptBaseClass.PERMISSION_DEBIT;
        private const int Animate = ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION;
        private int m_nextLocalId = 9000;

        private MockClientAPI Present(UUID id)
        {
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)m_nextLocalId++, IsChildAgent = false };
            presence.AbsolutePosition = new Vector3(100f, 100f, 30f);
            World.SceneContents.AddScenePresence(presence);
            return client;
        }

        private (SceneObjectPart Host, UUID Item, TaskInventoryItem Entry) ScriptedPrim()
        {
            SceneObjectPart host = Host();
            World.AddNewSceneObject(host.ParentGroup, false);   // in the scene: a permission question looks the avatar's mute list up there
            UUID item = UUID.Random();
            TaskInventoryItem entry = new TaskInventoryItem
            {
                ItemID = item, Name = "script", OwnerID = Owner, CreatorID = Owner, ParentID = host.UUID, ParentPartID = host.UUID, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
            };
            host.Inventory.AddInventoryItem(entry, false, false);
            return (host, item, entry);
        }

        private void Request(SceneObjectPart host, UUID item, UUID from, string mask)
        {
            Run(host, "default { state_entry() { llRequestPermissions(\"" + from + "\", " + mask + "); } }", item);
        }

        private int LastRuntimePermissionsEvent()
        {
            var posted = Engine.PostedScriptEvents.Last(e => e.Event.EventName == "run_time_permissions");
            return (int)posted.Event.Params[0];
        }

        [Test]
        public void ARequestForDebitFromAnotherAvatarIsRefusedAtOnceAndNoQuestionIsAsked()
        {
            UUID stranger = UUID.Random();
            MockClientAPI viewer = Present(stranger);
            var s = ScriptedPrim();

            Request(s.Host, s.Item, stranger, "PERMISSION_DEBIT");

            Assert.That(viewer.ScriptQuestions, Is.Empty, "the stranger is not asked: only the owner can give this");
            Assert.That(s.Entry.PermsMask, Is.EqualTo(0));
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(UUID.Zero));
            Assert.That(LastRuntimePermissionsEvent(), Is.EqualTo(0), "the script is told it was refused, as for any refusal");
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "and one line says why");
        }

        [Test]
        public void ARequestForDebitAndSomethingElseFromAnotherAvatarAsksForTheOtherThingOnly()
        {
            UUID stranger = UUID.Random();
            MockClientAPI viewer = Present(stranger);
            var s = ScriptedPrim();

            Request(s.Host, s.Item, stranger, "PERMISSION_DEBIT | PERMISSION_TRIGGER_ANIMATION");

            Assert.That(viewer.ScriptQuestions.Select(q => q.Question), Is.EqualTo(new[] { Animate }));
            viewer.AnswerScript(s.Host.UUID, s.Item, Debit | Animate);   // a viewer that answers with more than it was asked
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Animate), "the debit bit is not in what was stored");
            Assert.That(LastRuntimePermissionsEvent(), Is.EqualTo(Animate));
        }

        [Test]
        public void TheOwnerIsAskedForDebitAndWhatTheOwnerGrantsIsStoredAndPays()
        {
            MockClientAPI viewer = Present(Owner);
            var s = ScriptedPrim();

            Request(s.Host, s.Item, Owner, "PERMISSION_DEBIT");

            Assert.That(viewer.ScriptQuestions.Select(q => q.Question), Is.EqualTo(new[] { Debit }));
            viewer.AnswerScript(s.Host.UUID, s.Item, Debit);
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Debit));
            Assert.That(s.Entry.PermsGranter, Is.EqualTo(Owner));
            Assert.That(LastRuntimePermissionsEvent(), Is.EqualTo(Debit));
        }

        [Test]
        public void AnAnswerIsHeldToWhatWasAskedFor()
        {
            MockClientAPI viewer = Present(Owner);
            var s = ScriptedPrim();

            Request(s.Host, s.Item, Owner, "PERMISSION_TRIGGER_ANIMATION");
            viewer.AnswerScript(s.Host.UUID, s.Item, Animate | Debit | ScriptBaseClass.PERMISSION_TAKE_CONTROLS);

            Assert.That(s.Entry.PermsMask, Is.EqualTo(Animate), "a script asked for the animation permission and got no debit permission its owner never saw a question about");
        }

        [Test]
        public void AnAnswerThatArrivesWithNoQuestionOutstandingChangesNothing()
        {
            MockClientAPI viewer = Present(Owner);
            var s = ScriptedPrim();
            Request(s.Host, s.Item, Owner, "PERMISSION_TRIGGER_ANIMATION");
            viewer.AnswerScript(s.Host.UUID, s.Item, Animate);
            viewer.AnswerScript(s.Host.UUID, s.Item, Debit);   // a second answer to the one question
            Assert.That(s.Entry.PermsMask, Is.EqualTo(Animate));
        }

        [Test]
        public void ADeededObjectCannotBeGrantedDebitByAnyone()
        {
            MockClientAPI viewer = Present(Owner);
            var s = ScriptedPrim();
            s.Host.GroupID = Owner;   // owned by a group: its owner id is the group's

            Request(s.Host, s.Item, Owner, "PERMISSION_DEBIT");

            Assert.That(viewer.ScriptQuestions, Is.Empty);
            Assert.That(s.Entry.PermsMask & Debit, Is.EqualTo(0));
        }
    }
}
