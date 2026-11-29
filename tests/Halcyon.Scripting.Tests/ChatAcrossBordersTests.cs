using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Handoff brief 110, part 1: what chat does at a region border, region by region, before and after the relay. Second Life carries whisper, say and shout across a border, from the chat bar and from scripts
    /// alike (measured by the owner on 2026-11-29: see docs/compatibility.md); Halcyon carried it only between regions of one process. The tests that pass say what stays as it is; those marked
    /// <c>[Explicit]</c> are the defect part 2 fixes (a gap test is red until its fix is in, and an explicit test is not run by <c>mise run test</c>), and part 2 takes the mark off.
    /// <para>
    /// Two of <see cref="ChatProcess"/> are two processes on a grid, a region each, neighbours of each other and answering on their own HTTP ports; one with two regions is two regions co-hosted in a process. The
    /// avatars stand 5 m either side of the border between region (1000, 1000) and region (1001, 1000), 10 m apart.
    /// </para>
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatAcrossBordersTests
    {
        private const string Defect = "Brief 110 part 2: chat does not cross to a region in another process (and listens never hear another region's chat)";

        private static readonly Vector3 WestOfTheBorder = new Vector3(251f, 128f, 30f);
        private static readonly Vector3 EastOfTheBorder = new Vector3(5f, 128f, 30f);

        // ---- regions of one process: what works today and must go on working

        [Test]
        public void AnAvatarsSayIsHeardByAnAvatarInTheNeighbouringRegionOfTheSameProcess()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], WestOfTheBorder, "Sally Speaker");
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], EastOfTheBorder, "Lena Listener");

            process.AvatarSays(speaker, "hello across the border");

            Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "hello across the border" }));
            Assert.That(listener.ChatLines[0].FromName, Is.EqualTo("Sally Speaker"));
            Assert.That(speaker.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "hello across the border" }), "the speaker hears themselves, as always");
        }

        [Test]
        public void AnObjectsSayOnChannelZeroIsHeardByAnAvatarInTheNeighbouringRegionOfTheSameProcess()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            SceneObjectPart speaker = process.AddPrim(process.Scenes[0], WestOfTheBorder, "Talker");
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], EastOfTheBorder);

            process.ObjectSays(speaker, "hello from a script");

            Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "hello from a script" }));
            Assert.That(listener.ChatLines[0].FromName, Is.EqualTo("Talker"));
        }

        [TestCase(ChatTypeEnum.Whisper, 10f, true)]
        [TestCase(ChatTypeEnum.Whisper, 11f, false)]
        [TestCase(ChatTypeEnum.Say, 30f, true)]
        [TestCase(ChatTypeEnum.Say, 31f, false)]
        [TestCase(ChatTypeEnum.Shout, 100f, true)]
        [TestCase(ChatTypeEnum.Shout, 101f, false)]
        public void TheDistanceSettingsDecideWhatReachesAnAvatarAcrossTheBorder(ChatTypeEnum type, float metresApart, bool heard)
        {
            // the speaker 1 m from the border, the listener beyond it
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], new Vector3(255f, 128f, 30f));
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], new Vector3(metresApart - 1f, 128f, 30f));

            process.AvatarSays(speaker, "in range?", type);

            Assert.That(listener.ChatLines.Count, Is.EqualTo(heard ? 1 : 0));
        }

        [Test]
        public void TypingAndTheDebugChannelStayInTheirRegion()
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], WestOfTheBorder);
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], EastOfTheBorder);

            process.AvatarSays(speaker, "", ChatTypeEnum.StartTyping);
            process.AvatarSays(speaker, "debug", ChatTypeEnum.Say, 2147483647);

            Assert.That(listener.ChatLines, Is.Empty);
        }

        // ---- the defect: regions of one process, listens

        [TestCase(0)]
        [TestCase(5)]
        [Explicit(Defect)]
        public void AListenInTheNeighbouringRegionOfTheSameProcessHearsAnObjectsSay(int channel)
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            SceneObjectPart speaker = process.AddPrim(process.Scenes[0], WestOfTheBorder, "Talker");
            SceneObjectPart host = process.AddPrim(process.Scenes[1], EastOfTheBorder, "Hearer");
            process.AddListen(process.Scenes[1], host, channel);

            process.ObjectSays(speaker, "psst", ChatTypeEnum.Say, channel);

            Assert.That(process.HeardBy(process.Scenes[1]), Is.EqualTo(new[] { new ChatProcess.Heard(channel, "Talker", speaker.UUID, "psst") }));
        }

        // ---- the defect: regions in two processes

        private static (ChatProcess west, ChatProcess east) TwoProcesses()
        {
            ChatProcess west = new ChatProcess((1000, 1000));
            ChatProcess east = new ChatProcess((1001, 1000));
            ChatProcess.BecomeNeighbours(west, east);
            return (west, east);
        }

        [Test]
        [Explicit(Defect)]
        public void AnAvatarsSayIsHeardByAnAvatarInANeighbouringProcess()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder, "Sally Speaker");
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder, "Lena Listener");

                west.AvatarSays(speaker, "hello across the border");

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True, "the line arrived");
                Assert.That(listener.ChatLines[0].Message, Is.EqualTo("hello across the border"));
                Assert.That(listener.ChatLines[0].FromName, Is.EqualTo("Sally Speaker"));
            }
        }

        [Test]
        [Explicit(Defect)]
        public void AnObjectsSayOnChannelZeroIsHeardByAnAvatarInANeighbouringProcess()
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                SceneObjectPart speaker = west.AddPrim(WestOfTheBorder, "Talker");
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder);

                west.ObjectSays(speaker, "hello from a script");

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True, "the line arrived");
                Assert.That(listener.ChatLines[0].Message, Is.EqualTo("hello from a script"));
                Assert.That(listener.ChatLines[0].FromName, Is.EqualTo("Talker"));
            }
        }

        [TestCase(0)]
        [TestCase(5)]
        [Explicit(Defect)]
        public void AListenInANeighbouringProcessHearsAnObjectsSay(int channel)
        {
            (ChatProcess west, ChatProcess east) = TwoProcesses();
            using (west)
            using (east)
            {
                SceneObjectPart speaker = west.AddPrim(WestOfTheBorder, "Talker");
                SceneObjectPart host = east.AddPrim(EastOfTheBorder, "Hearer");
                east.AddListen(east.Scene, host, channel);

                west.ObjectSays(speaker, "psst", ChatTypeEnum.Say, channel);

                List<ChatProcess.Heard> heard = null;
                Assert.That(ChatProcess.Eventually(() => (heard = east.HeardBy(east.Scene)).Count > 0), Is.True, "the listen heard it");
                Assert.That(heard, Is.EqualTo(new[] { new ChatProcess.Heard(channel, "Talker", speaker.UUID, "psst") }));
            }
        }
    }
}
