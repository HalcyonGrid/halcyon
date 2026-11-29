using System;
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
    /// Handoff brief 110, parts 1 and 2: what chat does at a region border, region by region. Second Life carries whisper, say and shout across a border, from the chat bar and from scripts alike
    /// (measured by the owner on 2026-11-29: see docs/compatibility.md); Halcyon carried it only between regions of one process. Part 1 wrote these as characterisations (what worked, and what did not, as
    /// <c>[Explicit]</c> tests that were red); part 2 relays chat to a neighbour in another process and to the listens of a neighbour in this one, and the explicit tests became ordinary ones.
    /// <para>
    /// Two of <see cref="ChatProcess"/> are two processes on a grid, a region each, neighbours of each other and answering on their own HTTP ports; one with two regions is two regions co-hosted in a process. The
    /// avatars stand 5 m either side of the border between region (1000, 1000) and region (1001, 1000), 10 m apart.
    /// </para>
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatAcrossBordersTests
    {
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

        // The obsolete chat type 3 is a say, everywhere (owner decision on the review of brief 110, finding 5): it had no distance of its own, and reached every avatar of a region and of the co-hosted ones.

        [TestCase(10f, 250f, false)]   // speaker 10 m inside the west region, listener 250 m inside the east one: 496 m apart
        [TestCase(251f, 20f, true)]    // 5 + 20 = 25 m
        public void TheObsoleteTypeIsASayForAnAvatarInANeighbouringRegionOfTheSameProcess(float speakerX, float listenerX, bool heard)
        {
            using ChatProcess process = new ChatProcess((1000, 1000), (1001, 1000));
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], new Vector3(speakerX, 128f, 30f), "Sally Speaker");
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], new Vector3(listenerX, 128f, 30f), "Lena Listener");

            process.AvatarSays(speaker, "old kind of say", (ChatTypeEnum)3);

            Assert.That(listener.ChatLines.Count, Is.EqualTo(heard ? 1 : 0));
            if (heard)
                Assert.That(listener.ChatLines[0].Type, Is.EqualTo((byte)ChatTypeEnum.Say), "and it is shown as a say");
        }

        // One line is one line: never delivered twice (the loop over the process's regions, the relay and the listens are three paths to the same avatar).
        [TestCase(1, true)]
        [TestCase(1, false)]
        [TestCase(3, true)]
        [TestCase(3, false)]
        [TestCase(0, true)]
        [TestCase(2, false)]
        public void AnAvatarsLineIsShownOnceToAnAvatarOfTheNeighbouringRegionOfTheSameProcessWithTheRelayOnOrOff(int type, bool relay)
        {
            Action<Halcyon.Configuration.IConfigSource> config = c => c.Configs["Chat"].Set("relay_across_borders", relay ? "true" : "false");
            using ChatProcess process = new ChatProcess(config, (1000, 1000), (1001, 1000));
            MockClientAPI speaker = process.AddAvatar(process.Scenes[0], new Vector3(255f, 128f, 30f), "Sally Speaker");
            MockClientAPI listener = process.AddAvatar(process.Scenes[1], new Vector3(2f, 128f, 30f), "Lena Listener");
            MockClientAPI sameRegion = process.AddAvatar(process.Scenes[0], new Vector3(250f, 128f, 30f), "Same Region");
            SceneObjectPart talker = process.AddPrim(process.Scenes[0], new Vector3(255f, 130f, 30f), "Talker");

            process.AvatarSays(speaker, "from an avatar", (ChatTypeEnum)type);
            process.ObjectSays(talker, "from an object", (ChatTypeEnum)type == (ChatTypeEnum)3 ? ChatTypeEnum.Say : (ChatTypeEnum)type);

            Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from an avatar", "from an object" }));
            Assert.That(sameRegion.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from an avatar", "from an object" }));
            Assert.That(speaker.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "from an avatar", "from an object" }), "the speaker too, once");
        }

        [Test]
        public void TheObsoleteTypeIsASayInOneRegionToo()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            MockClientAPI speaker = process.AddAvatar(new Vector3(20f, 128f, 30f));
            MockClientAPI near = process.AddAvatar(new Vector3(40f, 128f, 30f));
            MockClientAPI far = process.AddAvatar(new Vector3(200f, 128f, 30f));

            process.AvatarSays(speaker, "old kind of say", (ChatTypeEnum)3);

            Assert.That(near.ChatLines.Count, Is.EqualTo(1));
            Assert.That(far.ChatLines, Is.Empty);
        }

        [Test]
        public void ALineOfTheObsoleteTypeIsHeardByAListenAsASay()
        {
            using ChatProcess process = new ChatProcess((1000, 1000));
            MockClientAPI speaker = process.AddAvatar(new Vector3(20f, 128f, 30f), "Sally Speaker");
            SceneObjectPart near = process.AddPrim(new Vector3(40f, 128f, 30f), "Near");
            SceneObjectPart far = process.AddPrim(new Vector3(200f, 128f, 30f), "Far");
            process.AddListen(process.Scene, near, 0);
            process.AddListen(process.Scene, far, 0);

            process.AvatarSays(speaker, "old kind of say", (ChatTypeEnum)3);

            Assert.That(process.HeardBy(process.Scene).Count, Is.EqualTo(1), "the listen in say range heard it, the one 180 m away did not");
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
