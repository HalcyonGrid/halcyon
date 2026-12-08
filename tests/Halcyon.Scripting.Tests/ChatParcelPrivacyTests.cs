using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What the parcel option "Avatars on other parcels can see and chat with avatars on this parcel" (<c>SeeAVs</c>) does to chat (handoff brief 123 item P1). Second Life's Knowledge Base says that with
    /// it off the avatars on the parcel cannot be seen by avatars outside it and the reverse, that nearby text chat is blocked in both directions, that group chat, voice, gesture sounds and object
    /// sounds are not affected, and that other objects are not affected. So here: avatar chat between an avatar on the parcel and an avatar on another parcel is not delivered either way, whisper, say
    /// and shout alike, in one region and across a region border (a region border is always a parcel edge); chat of objects is not affected, and a listen follows the same line as seeing (ADR 0049 point 9; the listen tests are in ListenParcelPrivacyTests); avatars on the same parcel hear each other
    /// as before. An avatar is on the parcel its position is in. The chat of an avatar on a closed parcel is not relayed to another region at all, and a line relayed from another region is not
    /// delivered to an avatar on a closed parcel: a neighbour of 10.0.x cannot be told to filter, so the sender keeps it back. Not run in Second Life yet (check 110b, parts C and D).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatParcelPrivacyTests
    {
        // A closed parcel over the west 64 m of the region (x from 0 to 64), the rest of the region one open parcel.
        private const float Edge = 64f;

        private static ChatProcess OneRegionWithAClosedWestStrip()
        {
            ChatProcess process = new ChatProcess((1000, 1000));
            process.MakeParcel(process.Scene, 0, 0, 64, 256, seeAvs: false);
            return process;
        }

        [TestCase(ChatTypeEnum.Whisper)]
        [TestCase(ChatTypeEnum.Say)]
        [TestCase(ChatTypeEnum.Shout)]
        public void AnAvatarOnAClosedParcelIsNotHeardByAnAvatarOutsideItAndTheReverse(ChatTypeEnum type)
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI inside = process.AddAvatar(new Vector3(60f, 128f, 30f), "Ina Inside");
            MockClientAPI outside = process.AddAvatar(new Vector3(68f, 128f, 30f), "Otto Outside");

            process.AvatarSays(inside, "from inside", type);
            process.AvatarSays(outside, "from outside", type);

            Assert.That(outside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from outside" }), "only the avatar's own line");
            Assert.That(inside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from inside" }), "only the avatar's own line");
        }

        [Test]
        public void AvatarsOnTheSameClosedParcelHearEachOtherAndThemselves()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI one = process.AddAvatar(new Vector3(50f, 128f, 30f));
            MockClientAPI two = process.AddAvatar(new Vector3(55f, 128f, 30f));

            process.AvatarSays(one, "together");

            Assert.That(one.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "together" }));
            Assert.That(two.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "together" }));
        }

        [Test]
        public void AvatarsOnTwoOpenParcelsHearEachOtherWhileAThirdParcelIsClosed()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            process.MakeParcel(process.Scene, 128, 0, 256, 256);   // a second open parcel in the east half
            MockClientAPI middle = process.AddAvatar(new Vector3(100f, 128f, 30f));
            MockClientAPI east = process.AddAvatar(new Vector3(130f, 128f, 30f));
            MockClientAPI closed = process.AddAvatar(new Vector3(60f, 128f, 30f));

            process.AvatarSays(middle, "between open parcels", ChatTypeEnum.Shout);

            Assert.That(east.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "between open parcels" }));
            Assert.That(closed.ChatLines, Is.Empty);
        }

        [Test]
        public void AnAvatarIsOnTheParcelItsPositionIsInEvenOnTheLineBetweenTwo()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI justInside = process.AddAvatar(new Vector3(Edge - 0.1f, 128f, 30f));
            MockClientAPI onTheLine = process.AddAvatar(new Vector3(Edge, 128f, 30f));
            MockClientAPI justOutside = process.AddAvatar(new Vector3(Edge + 0.5f, 128f, 30f));

            process.AvatarSays(justInside, "from the last cell inside");
            process.AvatarSays(onTheLine, "from the line");

            Assert.That(justInside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the last cell inside" }), "the line is the first cell outside: it does not reach back in");
            Assert.That(onTheLine.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the line" }));
            Assert.That(justOutside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the line" }), "the line and the avatar beside it are on the same open parcel");
        }

        [Test]
        public void ObjectsChatIsNotAffectedInEitherDirection()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI inside = process.AddAvatar(new Vector3(60f, 128f, 30f));
            MockClientAPI outside = process.AddAvatar(new Vector3(68f, 128f, 30f));
            SceneObjectPart insideObject = process.AddPrim(new Vector3(58f, 130f, 30f), "Inner");
            SceneObjectPart outsideObject = process.AddPrim(new Vector3(70f, 130f, 30f), "Outer");

            process.ObjectSays(insideObject, "object inside");
            process.ObjectSays(outsideObject, "object outside");

            Assert.That(inside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "object inside", "object outside" }));
            Assert.That(outside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "object inside", "object outside" }));
        }

        [Test]
        public void AListenFollowsTheZoneItHearsTheAvatarsOfItsParcelAndNotTheOnesOnAClosedParcelWhenItIsOutside()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI inside = process.AddAvatar(new Vector3(60f, 128f, 30f), "Ina Inside");
            SceneObjectPart outer = process.AddPrim(new Vector3(70f, 128f, 30f), "Outer hearer");
            SceneObjectPart inner = process.AddPrim(new Vector3(55f, 128f, 30f), "Inner hearer");
            process.AddListen(process.Scene, outer, 0);

            process.AvatarSays(inside, "heard by no script outside");
            Assert.That(process.HeardBy(process.Scene), Is.Empty, "ADR 0049 point 9: the listen of an object outside a closed parcel does not hear the avatars on it (a listen was an exception here before)");

            process.AddListen(process.Scene, inner, 0);
            process.AvatarSays(inside, "heard by the script on the parcel");
            Assert.That(process.HeardBy(process.Scene).Select(h => h.Message), Is.EqualTo(new[] { "heard by the script on the parcel" }));
        }

        [Test]
        public void OpeningTheParcelAgainLetsTheChatThroughAndClosingItStopsIt()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI inside = process.AddAvatar(new Vector3(60f, 128f, 30f));
            MockClientAPI outside = process.AddAvatar(new Vector3(68f, 128f, 30f));

            process.AvatarSays(inside, "closed");
            process.SetSeeAvs(process.Scene, 30f, 128f, true);
            process.AvatarSays(inside, "open");
            process.SetSeeAvs(process.Scene, 30f, 128f, false);
            process.AvatarSays(inside, "closed again");

            Assert.That(outside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "open" }));
        }

        [Test]
        public void ClosingTheParcelOfTheListenerIsEnoughNotJustTheSpeakers()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            process.MakeParcel(process.Scene, 128, 0, 256, 256, seeAvs: false);   // the east half is closed, the west half open
            MockClientAPI west = process.AddAvatar(new Vector3(100f, 128f, 30f));
            MockClientAPI east = process.AddAvatar(new Vector3(130f, 128f, 30f));

            process.AvatarSays(west, "to the closed one");

            Assert.That(east.ChatLines, Is.Empty);
        }

        [TestCase(ChatTypeEnum.StartTyping)]
        [TestCase(ChatTypeEnum.StopTyping)]
        public void TheTypingIndicatorsFollowTheSameRuleAsTheLineTheyAnnounce(ChatTypeEnum type)
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI inside = process.AddAvatar(new Vector3(60f, 128f, 30f));
            MockClientAPI sameParcel = process.AddAvatar(new Vector3(55f, 128f, 30f));
            MockClientAPI outside = process.AddAvatar(new Vector3(68f, 128f, 30f));
            MockClientAPI outsideNeighbour = process.AddAvatar(new Vector3(72f, 128f, 30f));

            process.AvatarSays(inside, "", type);
            process.AvatarSays(outside, "", type);

            Assert.That(sameParcel.ChatLines.Select(l => l.Type), Is.EqualTo(new[] { (byte)type }), "on the closed parcel the indicator of the one beside is seen");
            Assert.That(outsideNeighbour.ChatLines.Select(l => l.Type), Is.EqualTo(new[] { (byte)type }), "outside, the indicator of the one outside is seen and that of the one inside is not");
            Assert.That(inside.ChatLines.Select(l => l.Type), Is.EqualTo(new[] { (byte)type }), "the one inside is told only of its own");
        }

        // ---- the zone: chat follows the same line as seeing (ADR 0049 point 1 and question 5)

        private const float Sky = 250f;   // far above the ground and 50 m of the test scene's terrain

        [Test]
        public void AnAvatarAboveTheLineOfAClosedParcelChatsWithAvatarsOutsideBothWays()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI skybox = process.AddAvatar(new Vector3(60f, 128f, Sky), "Sky Box");
            MockClientAPI outside = process.AddAvatar(new Vector3(68f, 128f, Sky), "Otto Outside");

            process.AvatarSays(skybox, "from the skybox");
            process.AvatarSays(outside, "from outside");

            Assert.That(outside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the skybox", "from outside" }));
            Assert.That(skybox.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the skybox", "from outside" }));
        }

        [Test]
        public void AnAvatarAboveTheLineAndOneOnTheGroundOfTheSameClosedParcelDoNotHearEachOther()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI skybox = process.AddAvatar(new Vector3(60f, 128f, Sky), "Sky Box");
            MockClientAPI ground = process.AddAvatar(new Vector3(62f, 128f, 30f), "Gus Ground");

            process.AvatarSays(skybox, "from above");
            process.AvatarSays(ground, "from below");

            Assert.That(skybox.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from above" }), "one zone for seeing and chatting: two avatars that cannot see each other cannot hear each other");
            Assert.That(ground.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from below" }));
        }

        [Test]
        public void AnAvatarOnTheGroundOfAClosedParcelDoesNotHearOneAboveTheLineOnOpenLandNextToItEither()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI ground = process.AddAvatar(new Vector3(60f, 128f, 30f));
            MockClientAPI sky = process.AddAvatar(new Vector3(68f, 128f, Sky));

            process.AvatarSays(sky, "from the open sky");

            Assert.That(ground.ChatLines, Is.Empty, "an avatar above the line is open, and the one on the ground is not");
        }

        [Test]
        public void ChatFollowsAnAvatarThatWalksOntoTheParcelWithoutAFrameBetween()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI walker = process.AddAvatar(new Vector3(68f, 128f, 30f));
            MockClientAPI outside = process.AddAvatar(new Vector3(72f, 128f, 30f));
            process.Scene.GetScenePresence(walker.AgentId).AbsolutePosition = new Vector3(60f, 128f, 30f);

            process.AvatarSays(walker, "now inside");

            Assert.That(outside.ChatLines, Is.Empty, "the speaker's zone is looked at when the line is spoken");
        }

        [Test]
        public void TheLineOfAnAvatarAboveTheLineOfAClosedParcelIsRelayedToTheListensNextDoor()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.MakeParcel(process.Scenes[0], 192, 0, 256, 256, seeAvs: false);
            SceneObjectPart host = process.AddPrim(process.Scenes[1], new Vector3(6f, 128f, Sky), "Hearer");
            process.AddListen(process.Scenes[1], host, 0);
            MockClientAPI skybox = process.AddAvatar(process.Scenes[0], new Vector3(251f, 128f, Sky));

            process.AvatarSays(skybox, "from the open sky");

            Assert.That(process.HeardBy(process.Scenes[1]).Select(h => h.Message).ToList(), Is.EqualTo(new[] { "from the open sky" }), "above the line the avatar is open, so its line is relayed");
        }

        [Test]
        public void ARelayedLineIsDeliveredToAnAvatarAboveTheLineOfAClosedParcelHere()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                east.MakeParcel(east.Scene, 0, 0, 16, 256, seeAvs: false);
                MockClientAPI speaker = west.AddAvatar(new Vector3(251f, 128f, Sky), "Sally Speaker");
                MockClientAPI sky = east.AddAvatar(new Vector3(5f, 130f, Sky), "Sky Box");

                west.AvatarSays(speaker, "hello across");

                Assert.That(ChatProcess.Eventually(() => sky.ChatLines.Count == 1), Is.True, "the avatar above the line is open, as to seeing");
            }
        }

        // ---- what a line costs: the speaker's parcel once, nobody out of range at all

        private static (int[] counter, ILandChannel channel) CountingLandChannel(Scene scene)
        {
            ILandChannel real = scene.LandChannel;
            int[] lookups = new int[1];
            ILandChannel counting = Substitute.For<ILandChannel>();
            counting.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(call => { lookups[0]++; return real.GetLandObject(call.ArgAt<float>(0), call.ArgAt<float>(1)); });
            counting.GetNearestLandObjectInRegion(Arg.Any<float>(), Arg.Any<float>()).Returns(call => { lookups[0]++; return real.GetNearestLandObjectInRegion(call.ArgAt<float>(0), call.ArgAt<float>(1)); });
            return (lookups, counting);
        }

        [Test]
        public void AnAvatarOutOfRangeCostsNoParcelLookupAndTheSpeakersParcelIsLookedUpOncePerLine()
        {
            using ChatProcess process = OneRegionWithAClosedWestStrip();
            MockClientAPI speaker = process.AddAvatar(new Vector3(128f, 128f, 30f), "Sam Speaker");
            for (int i = 0; i < 5; i++)
                process.AddAvatar(new Vector3(130f + i, 128f, 30f));      // five in range of a say
            for (int i = 0; i < 20; i++)
                process.AddAvatar(new Vector3(200f + i, 20f, 30f));       // twenty far out of range (a say reaches 20 m)

            (int[] lookups, ILandChannel counting) = CountingLandChannel(process.Scene);
            process.Scene.LandChannel = counting;
            process.AvatarSays(speaker, "one line");

            // five listeners and the speaker's own presence are in range: their parcels, and the speaker's once; the relay to the neighbours may look the speaker up once more
            Assert.That(lookups[0], Is.LessThanOrEqualTo(6 + 1 + 1), "the twenty out of range cost nothing, and the speaker's parcel is not looked up for each listener");
        }

        // ---- across a region border: the regions of one process

        [Test]
        public void AnAvatarOnAClosedParcelAtTheBorderIsNotHeardAcrossItAndDoesNotHearAcrossItInOneProcess()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.MakeParcel(process.Scenes[0], 192, 0, 256, 256, seeAvs: false);   // the east edge of the west region
            MockClientAPI inside = process.AddAvatar(process.Scenes[0], new Vector3(251f, 128f, 30f), "Ina Inside");
            MockClientAPI across = process.AddAvatar(process.Scenes[1], new Vector3(5f, 128f, 30f), "Ari Across");

            process.AvatarSays(inside, "from the closed edge");
            process.AvatarSays(across, "from across");

            Assert.That(across.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from across" }));
            Assert.That(inside.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from the closed edge" }));
        }

        [Test]
        public void AClosedParcelThatCoversAWholeRegionKeepsItsChatInsideAtTheBorder()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.SetSeeAvs(process.Scenes[1], 128f, 128f, false);
            MockClientAPI west = process.AddAvatar(process.Scenes[0], new Vector3(251f, 128f, 30f));
            MockClientAPI east = process.AddAvatar(process.Scenes[1], new Vector3(5f, 128f, 30f));
            MockClientAPI eastFar = process.AddAvatar(process.Scenes[1], new Vector3(12f, 128f, 30f));

            process.AvatarSays(west, "west says");
            process.AvatarSays(east, "east says");

            Assert.That(west.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "west says" }));
            Assert.That(east.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "east says" }));
            Assert.That(eastFar.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "east says" }), "inside the closed region they hear each other");
        }

        [Test]
        public void ObjectChatAndListensCrossTheBorderOfAClosedRegionAsBefore()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.SetSeeAvs(process.Scenes[1], 128f, 128f, false);
            SceneObjectPart talker = process.AddPrim(process.Scenes[0], new Vector3(251f, 128f, 30f), "Talker");
            MockClientAPI east = process.AddAvatar(process.Scenes[1], new Vector3(5f, 128f, 30f));
            SceneObjectPart host = process.AddPrim(process.Scenes[1], new Vector3(6f, 128f, 30f), "Hearer");
            process.AddListen(process.Scenes[1], host, 0);

            process.ObjectSays(talker, "object across");

            Assert.That(east.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "object across" }));
            Assert.That(process.HeardBy(process.Scenes[1]).Select(h => h.Message), Is.EqualTo(new[] { "object across" }));
        }

        [Test]
        public void TheChatOfAnAvatarOnAClosedParcelIsNotRelayedToTheListensOfANeighbourInTheSameProcess()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            process.MakeParcel(process.Scenes[0], 192, 0, 256, 128, seeAvs: false);   // the south half of the border strip is closed, the north half open
            SceneObjectPart host = process.AddPrim(process.Scenes[1], new Vector3(6f, 128f, 30f), "Hearer");
            process.AddListen(process.Scenes[1], host, 0);
            MockClientAPI closedSpeaker = process.AddAvatar(process.Scenes[0], new Vector3(251f, 120f, 30f));
            MockClientAPI openSpeaker = process.AddAvatar(process.Scenes[0], new Vector3(251f, 140f, 30f));

            process.AvatarSays(closedSpeaker, "secret");
            process.AvatarSays(openSpeaker, "open");

            Assert.That(process.HeardBy(process.Scenes[1]).Select(h => h.Message), Is.EqualTo(new[] { "open" }), "a line that may not reach an avatar next door is not relayed at all");
        }

        // ---- across a region border: regions in two processes

        private static (ChatProcess west, ChatProcess east) TwoProcesses()
        {
            ChatProcess west = new ChatProcess((1000, 1000));
            ChatProcess east = new ChatProcess((1001, 1000));
            ChatProcess.BecomeNeighbours(west, east);
            return (west, east);
        }

        [Test]
        public void TheChatOfAnAvatarOnAClosedParcelIsNotSentToANeighbourInAnotherProcess()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                west.MakeParcel(west.Scene, 192, 0, 256, 128, seeAvs: false);   // the south half of the border strip is closed, the north half open
                MockClientAPI closedSpeaker = west.AddAvatar(new Vector3(251f, 120f, 30f), "Ina Inside");
                MockClientAPI openSpeaker = west.AddAvatar(new Vector3(251f, 140f, 30f), "Olly Open");
                MockClientAPI listener = east.AddAvatar(new Vector3(5f, 128f, 30f));
                SceneObjectPart host = east.AddPrim(new Vector3(6f, 128f, 30f), "Hearer");
                east.AddListen(east.Scene, host, 0);

                west.AvatarSays(closedSpeaker, "secret");
                west.AvatarSays(openSpeaker, "open");

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count >= 1), Is.True, "the open line arrived (lines of one speaker region arrive in order, so the secret one would have come first)");
                Thread.Sleep(300);
                Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "open" }));
                Assert.That(east.HeardBy(east.Scene).Select(h => h.Message), Is.EqualTo(new[] { "open" }), "nor to the listens");
            }
        }

        [Test]
        public void ALineFromANeighbourInAnotherProcessIsNotDeliveredToAnAvatarOnAClosedParcelHere()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                east.MakeParcel(east.Scene, 0, 0, 16, 256, seeAvs: false);   // the border strip of the east region
                MockClientAPI speaker = west.AddAvatar(new Vector3(251f, 128f, 30f), "Sally Speaker");
                MockClientAPI closed = east.AddAvatar(new Vector3(5f, 128f, 30f), "Cleo Closed");
                MockClientAPI open = east.AddAvatar(new Vector3(20f, 128f, 30f), "Opal Open");

                west.AvatarSays(speaker, "hello across");

                Assert.That(ChatProcess.Eventually(() => open.ChatLines.Count == 1), Is.True, "the line arrived, and the avatar on the open parcel heard it");
                Thread.Sleep(300);
                Assert.That(closed.ChatLines, Is.Empty, "the avatar on the closed parcel did not");
            }
        }

        [Test]
        public void AnObjectsLineFromANeighbourInAnotherProcessIsDeliveredToAnAvatarOnAClosedParcelHere()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                east.MakeParcel(east.Scene, 0, 0, 16, 256, seeAvs: false);
                SceneObjectPart talker = west.AddPrim(new Vector3(251f, 128f, 30f), "Talker");
                MockClientAPI closed = east.AddAvatar(new Vector3(5f, 128f, 30f));

                west.ObjectSays(talker, "object across");

                Assert.That(ChatProcess.Eventually(() => closed.ChatLines.Count == 1), Is.True);
                Assert.That(closed.ChatLines[0].Message, Is.EqualTo("object across"));
            }
        }
    }
}
