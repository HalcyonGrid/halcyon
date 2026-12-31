using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The answer to a script's dialog is the one chat line a listen hears from a hidden avatar (ADR 0049 point 9): the object that asked hears it whatever the zones are, and <b>no other listen does</b>. Every other
    /// listen follows the zone rule, as it does for any line of an avatar.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ListenDialogReplyTests
    {
        private static OSChatMessage ReplyOf(ChatProcess process, PrivacyWorld.Avatar avatar, SceneObjectPart asker, int channel)
        {
            // what LLClientView.HandlerScriptDialogReply raises: a say on the dialog's channel at the asking object's position, flagged as a dialog reply and carrying the object that asked
            return new OSChatMessage
            {
                Channel = channel, From = string.Empty, Message = "Open", Type = ChatTypeEnum.Say, Scene = process.Scene, IsScriptDialogReply = true, DialogObjectId = asker.UUID,
                SenderUUID = avatar.Id, DestinationUUID = UUID.Zero, Position = asker.AbsolutePosition,
            };
        }

        [Test]
        public void AnotherObjectOutsideDoesNotHearAHiddenAvatarsAnswerToADialog()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            PrivacyWorld land = new PrivacyWorld(process.Scene);
            land.MakeParcel(0, 0, 64, 256, seeAvs: false);

            PrivacyWorld.Avatar hidden = land.AddAvatar(new Vector3(50f, 128f, 30f), "Hidden Resident");
            SceneObjectPart door = process.AddPrim(new Vector3(60f, 128f, 30f), "Door");          // the object that asked
            SceneObjectPart eavesdropper = process.AddPrim(new Vector3(70f, 128f, 30f), "Ear");   // outside, 10 m from the door, never asked anything
            process.AddListen(process.Scene, eavesdropper, -777);

            process.Chat.OnChatFromClientInternal(hidden.Viewer, ReplyOf(process, hidden, door, -777)).GetAwaiter().GetResult();

            string[] heard = process.HeardBy(process.Scene).Select(h => h.Name + ":" + h.Message).ToArray();
            Assert.That(heard, Is.Empty, "an outside object that never asked hears a hidden avatar's dialog answer (its name and key) through the dialog exemption");
        }

        [Test]
        public void TheObjectThatAskedHearsTheAnswerWhateverTheZones()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            PrivacyWorld land = new PrivacyWorld(process.Scene);
            land.MakeParcel(0, 0, 64, 256, seeAvs: false);

            PrivacyWorld.Avatar hidden = land.AddAvatar(new Vector3(50f, 128f, 30f), "Hidden Resident");
            SceneObjectPart door = process.AddPrim(new Vector3(60f, 128f, 30f), "Door");   // the object that asked: outside the closed parcel, as the avatar's zone differs
            process.AddListen(process.Scene, door, -777);

            process.Chat.OnChatFromClientInternal(hidden.Viewer, ReplyOf(process, hidden, door, -777)).GetAwaiter().GetResult();

            string[] heard = process.HeardBy(process.Scene).Select(h => h.Message).ToArray();
            Assert.That(heard, Is.EqualTo(new[] { "Open" }), "the object that asked the question is answered");
        }
    }
}
