using System.Linq;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script's listen hears of an avatar on a closed parcel (ADR 0049 point 9, stage 7): the listen follows the zone. A listen hears the line of an avatar only when the zone of its object (the root
    /// prim's position; an attachment takes its wearer's) is the zone of the speaker, on channel 0 and on every other channel alike, in one region, and for a line relayed from a neighbouring region. Exempt:
    /// what a viewer answers to a dialog or text box (the script asked), and the speaker's own objects and the object the speaker sits on. Object chat is not affected. A listen of a bot is the bot's.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ListenParcelPrivacyTests
    {
        private static readonly Vector3 Inside = new Vector3(60f, 128f, 30f);
        private static readonly Vector3 Outside = new Vector3(70f, 128f, 30f);
        private static readonly Vector3 Sky = new Vector3(60f, 128f, 85f);

        private ChatProcess m_process;
        private PrivacyWorld m_land;

        [SetUp]
        public void SetUp()
        {
            m_process = new ChatProcess((1000, 1000));
            m_land = new PrivacyWorld(m_process.Scene);
            m_land.MakeParcel(0, 0, 64, 256, seeAvs: false);
        }

        [TearDown]
        public void TearDown()
        {
            m_land.Dispose();
            m_process.Dispose();
        }

        private PrivacyWorld.Avatar Speaker(Vector3 position, string name = "Sally Speaker")
        {
            return m_land.AddAvatar(position, name);
        }

        private SceneObjectPart ListenerAt(Vector3 position, int channel, UUID? owner = null, string name = "Hearer")
        {
            SceneObjectPart host = m_process.AddPrim(position, name);
            if (owner.HasValue)
                host.OwnerID = owner.Value;
            m_process.AddListen(m_process.Scene, host, channel);
            return host;
        }

        private void Say(PrivacyWorld.Avatar avatar, string text, int channel = 0, SceneObjectPart dialogOf = null, ChatTypeEnum type = ChatTypeEnum.Say)
        {
            m_process.AvatarSays(avatar.Viewer, text, type, channel, dialogOf);
        }

        private string[] Heard()
        {
            return m_process.HeardBy(m_process.Scene).Select(h => h.Message).ToArray();
        }

        [TestCase(0)]
        [TestCase(7)]
        [TestCase(-2147483648)]
        public void AListenOutsideAClosedParcelDoesNotHearAnAvatarOnItAndTheReverse(int channel)
        {
            PrivacyWorld.Avatar inside = Speaker(Inside, "Ina Inside");
            PrivacyWorld.Avatar outside = Speaker(Outside, "Otto Outside");
            SceneObjectPart outerEar = ListenerAt(Outside + new Vector3(2f, 0f, 0f), channel, name: "Outer");

            Say(inside, "from inside", channel: channel);
            Assert.That(Heard(), Is.Empty, "an avatar on a closed parcel is not heard by a listen outside it");

            Say(outside, "from outside", channel: channel);
            Assert.That(Heard(), Is.EqualTo(new[] { "from outside" }), "the avatar beside it on open land is");
            Assert.That(outerEar.UUID, Is.Not.EqualTo(UUID.Zero));
        }

        [TestCase(0)]
        [TestCase(7)]
        public void AListenOnAClosedParcelHearsTheAvatarsOnItAndNoOneOutside(int channel)
        {
            PrivacyWorld.Avatar inside = Speaker(Inside, "Ina Inside");
            PrivacyWorld.Avatar outside = Speaker(Outside, "Otto Outside");
            ListenerAt(new Vector3(56f, 128f, 30f), channel);

            Say(inside, "from inside", channel: channel);
            Say(outside, "from outside", channel: channel);

            Assert.That(Heard(), Is.EqualTo(new[] { "from inside" }), "the zone is the same for the speaker and the listen only on the parcel");
        }

        [Test]
        public void ThePositionsOfTheSpeakerAndOfTheListensRootPrimDecideNotThePositionOfAChildPrim()
        {
            PrivacyWorld.Avatar inside = Speaker(Inside);
            SceneObjectPart host = ListenerAt(Outside, 5);
            SceneObjectPart child = SceneUtil.RandomSOP("Child", 82000);
            host.ParentGroup.AddPart(child);
            child.OffsetPosition = new Vector3(-12f, 0f, 0f);   // the child hangs over the parcel; the root is outside it

            Say(inside, "to the root", channel: 5);

            Assert.That(Heard(), Is.Empty, "a listen takes the root prim's position for its zone as for its range");
        }

        [Test]
        public void AnAvatarAboveTheLineOfAClosedParcelIsHeardByListensOutsideItAndNotByOneOnTheGroundOfTheParcel()
        {
            PrivacyWorld.Avatar skybox = Speaker(Sky);
            SceneObjectPart open = ListenerAt(Sky + new Vector3(3f, 0f, 0f), 5, name: "Open");
            ListenerAt(Inside, 5, name: "Ground");

            Say(skybox, "from the sky", channel: 5, type: ChatTypeEnum.Shout);

            Assert.That(Heard(), Is.EqualTo(new[] { "from the sky" }), "the listen above the line hears it, the one on the ground of the parcel does not");
            Assert.That(open.UUID, Is.Not.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheZoneOfAListenIsReadWhenTheLineIsHeardAndFollowsAnObjectThatMoves()
        {
            PrivacyWorld.Avatar inside = Speaker(Inside);
            SceneObjectPart host = ListenerAt(Outside, 5);

            Say(inside, "one", channel: 5);
            host.ParentGroup.AbsolutePosition = new Vector3(56f, 128f, 30f);
            Say(inside, "two", channel: 5);
            host.ParentGroup.AbsolutePosition = Outside;
            Say(inside, "three", channel: 5);

            Assert.That(Heard(), Is.EqualTo(new[] { "two" }), "the object is on the parcel for the second line only");
        }

        [Test]
        public void TheSpeakersZoneIsReadWhenTheLineIsSpokenAndFollowsAnAvatarThatWalksOntoTheParcel()
        {
            PrivacyWorld.Avatar walker = Speaker(Outside);
            ListenerAt(Outside + new Vector3(3f, 0f, 0f), 5);

            Say(walker, "outside", channel: 5);
            m_land.MoveTo(walker, Inside);
            Say(walker, "inside", channel: 5);

            Assert.That(Heard(), Is.EqualTo(new[] { "outside" }));
        }

        [TestCase(0)]
        [TestCase(7)]
        public void TheAvatarsOwnObjectHearsItAcrossTheLine(int channel)
        {
            PrivacyWorld.Avatar owner = Speaker(Inside);
            ListenerAt(Outside, channel, owner: owner.Id, name: "Owner's command box");

            Say(owner, "do the thing", channel: channel);

            Assert.That(Heard(), Is.EqualTo(new[] { "do the thing" }), "a script is never deaf to its owner");
        }

        [Test]
        public void TheObjectTheAvatarSitsOnHearsItAcrossTheLine()
        {
            PrivacyWorld.Avatar rider = Speaker(Inside);
            SceneObjectPart vehicle = ListenerAt(Outside, 5, name: "Vehicle");
            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rider.Presence, vehicle.UUID);

            Say(rider, "go", channel: 5);

            Assert.That(Heard(), Is.EqualTo(new[] { "go" }), "a driver can steer a vehicle that is on the other side of the line");
        }

        [Test]
        public void AnAttachmentsListenIsInTheZoneOfItsWearer()
        {
            PrivacyWorld.Avatar wearer = Speaker(Outside, "Wanda Wearer");
            PrivacyWorld.Avatar inside = Speaker(Inside, "Ina Inside");
            PrivacyWorld.Avatar open = Speaker(Outside + new Vector3(4f, 0f, 0f), "Olga Open");
            SceneObjectGroup radio = m_land.Wear(wearer, "Radio");
            m_process.AddListen(m_process.Scene, radio.RootPart, 5);

            Say(inside, "from the parcel", channel: 5);
            Say(open, "from the open", channel: 5);
            m_land.MoveTo(wearer, new Vector3(56f, 120f, 30f));
            Say(inside, "from the parcel, wearer on it", channel: 5);
            Say(open, "from the open, wearer on it", channel: 5);

            Assert.That(Heard(), Is.EqualTo(new[] { "from the open", "from the parcel, wearer on it" }));
        }

        [Test]
        public void TheAnswerToADialogOrATextBoxIsHeardWhereverTheObjectIsAndAPlainLineOnTheChannelIsNot()
        {
            PrivacyWorld.Avatar inside = Speaker(Inside);
            SceneObjectPart asker = ListenerAt(Outside, -12345);

            Say(inside, "Yes", channel: -12345, dialogOf: asker);
            Say(inside, "typed on the channel", channel: -12345);

            Assert.That(Heard(), Is.EqualTo(new[] { "Yes" }), "a dialog's button is the script's own question answered");
        }

        [Test]
        public void ObjectChatIsHeardByListensOnEitherSideOfTheLine()
        {
            SceneObjectPart talkerInside = m_process.AddPrim(new Vector3(58f, 128f, 30f), "Talker");
            SceneObjectPart talkerOutside = m_process.AddPrim(new Vector3(72f, 128f, 30f), "Talker 2");
            ListenerAt(Outside, 5);
            ListenerAt(new Vector3(55f, 120f, 30f), 5, name: "Inner");

            m_process.ObjectSays(talkerInside, "object inside", channel: 5);
            m_process.ObjectSays(talkerOutside, "object outside", channel: 5);

            Assert.That(Heard().OrderBy(m => m).ToArray(), Is.EqualTo(new[] { "object inside", "object inside", "object outside", "object outside" }), "objects are not affected");
        }

        [Test]
        public void ALineOfABotIsHeardByListensAsAnAvatarsIs()
        {
            PrivacyWorld.Avatar bot = Speaker(Inside, "Bo Bot");
            bot.Presence.IsBot = true;
            ListenerAt(Outside, 5);

            Say(bot, "from a bot", channel: 5);

            Assert.That(Heard(), Is.Empty, "a bot is an avatar: on a closed parcel, it is not heard from outside");
        }

        [Test]
        public void ABotsListenIsTheBotsOwnAndFollowsTheBotsZone()
        {
            PrivacyWorld.Avatar bot = Speaker(Outside, "Bo Bot");
            bot.Presence.IsBot = true;
            PrivacyWorld.Avatar inside = Speaker(Inside, "Ina Inside");
            PrivacyWorld.Avatar open = Speaker(Outside + new Vector3(4f, 0f, 0f), "Olga Open");
            m_process.Comms[m_process.Scene].Listen(81999, UUID.Random(), bot.Id, 5, "", UUID.Zero, "");

            Say(inside, "to the parcel", channel: 5);
            Say(open, "to the bot", channel: 5);

            Assert.That(Heard(), Is.EqualTo(new[] { "to the bot" }), "a listen of a bot hears what the bot hears");
        }

        // ---- a line relayed from a neighbouring region

        [Test]
        public void ARelayedLineOfAnAvatarIsHeardOnlyByListensOfTheOpenZoneHereAndByTheSpeakersOwnObjects()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.MakeParcel(process.Scenes[1], 0, 0, 16, 256, seeAvs: false);   // the border strip of the east region is closed
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], new Vector3(251f, 128f, 30f), "Sally Speaker");
            SceneObjectPart closed = process.AddPrim(process.Scenes[1], new Vector3(6f, 128f, 30f), "Closed ear");
            SceneObjectPart open = process.AddPrim(process.Scenes[1], new Vector3(20f, 128f, 30f), "Open ear");
            SceneObjectPart own = process.AddPrim(process.Scenes[1], new Vector3(7f, 130f, 30f), "Own ear");
            own.OwnerID = speaker.AgentId;
            foreach (SceneObjectPart host in new[] { closed, open, own })
                process.AddListen(process.Scenes[1], host, 5);

            process.AvatarSays(speaker, "across", ChatTypeEnum.Shout, 5);

            var heard = process.HeardBy(process.Scenes[1]);
            Assert.That(heard.Count, Is.EqualTo(2), "the listen on the closed strip does not hear a line from outside it; the open one and the speaker's own do");
        }

        [Test]
        public void ARelayedLineOfAnObjectIsHeardByEveryListenHereAsBefore()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.MakeParcel(process.Scenes[1], 0, 0, 16, 256, seeAvs: false);
            SceneObjectPart talker = process.AddPrim(process.Scenes[0], new Vector3(251f, 128f, 30f), "Talker");
            SceneObjectPart closed = process.AddPrim(process.Scenes[1], new Vector3(6f, 128f, 30f), "Closed ear");
            process.AddListen(process.Scenes[1], closed, 5);

            process.ObjectSays(talker, "object across", channel: 5);

            Assert.That(process.HeardBy(process.Scenes[1]).Select(h => h.Message), Is.EqualTo(new[] { "object across" }));
        }

        [Test]
        public void ALineFromANeighbourInAnotherProcessIsNotHeardByAListenOnAClosedParcelHere()
        {
            ChatProcess west = new ChatProcess((1000, 1000));
            ChatProcess east = new ChatProcess((1001, 1000));
            ChatProcess.BecomeNeighbours(west, east);
            using (west)
            using (east)
            {
                east.MakeParcel(east.Scene, 0, 0, 16, 256, seeAvs: false);
                MockClientAPI speaker = west.AddAvatar(new Vector3(251f, 128f, 30f), "Sally Speaker");
                SceneObjectPart closed = east.AddPrim(new Vector3(6f, 128f, 30f), "Closed ear");
                SceneObjectPart open = east.AddPrim(new Vector3(20f, 128f, 30f), "Open ear");
                east.AddListen(east.Scene, closed, 5, name: "");
                east.AddListen(east.Scene, open, 5, name: "");

                west.AvatarSays(speaker, "across", ChatTypeEnum.Shout, 5);

                Assert.That(ChatProcess.Eventually(() => east.Comms[east.Scene].HasMessages()), Is.True, "the open listen heard it");
                Thread.Sleep(300);
                Assert.That(east.HeardBy(east.Scene).Count, Is.EqualTo(1), "and the one on the closed strip did not");
            }
        }
    }
}
