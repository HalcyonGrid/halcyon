using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The consents the region asks in a script dialog (ADR scripting/0006, brief 123 item B3 round 3; SECURITY): the registry that holds them, and the one place a dialog's reply is read, <c>LLClientView</c>'s
    /// handler of <c>ScriptDialogReply</c>, which checks for a pending consent <b>before</b> the reply becomes chat. The view is built without a circuit (as in <c>ViewerCameraPacketIdentityTests</c>).
    /// </summary>
    [TestFixture]
    public class ScriptConsentRegistryTests
    {
        private static readonly UUID Agent = UUID.Random();
        private static readonly UUID Session = UUID.Random();
        private static readonly UUID Object = UUID.Random();
        private static readonly UUID Item = UUID.Random();

        private ScriptConsentRegistry m_registry;
        private readonly List<string> m_answers = new List<string>();
        private bool m_valid;

        [SetUp]
        public void SetUp()
        {
            m_registry = new ScriptConsentRegistry();
            m_answers.Clear();
            m_valid = true;
        }

        private int Begin(UUID? item = null, UUID? obj = null, UUID? agent = null)
        {
            return m_registry.Begin(item ?? Item, obj ?? Object, agent ?? Agent, () => m_valid, label => m_answers.Add(label));
        }

        // ---------------------------------------------------------------- the registry

        [Test]
        public void TheChannelIsNegativeNeverZeroNeverTheDebugChannelAndDrawnAtRandom()
        {
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < 500; i++)
            {
                int channel = Begin(item: UUID.Random());
                Assert.That(channel, Is.LessThan(0));
                Assert.That(channel, Is.Not.EqualTo(0x7FFFFFFF));
                seen.Add(channel);
            }
            Assert.That(seen.Count, Is.GreaterThan(450));
        }

        [Test]
        public void AMatchingReplyIsConsumedOnceAndAnswersWithTheLabel()
        {
            int channel = Begin();

            Assert.That(m_registry.TryHandleReply(Agent, Object, channel, "Allow"), Is.True);
            Assert.That(m_answers, Is.EqualTo(new[] { "Allow" }));
            Assert.That(m_registry.PendingCount, Is.EqualTo(0));
            Assert.That(m_registry.TryHandleReply(Agent, Object, channel, "Allow"), Is.True, "a second reply is dropped, not chat");
            Assert.That(m_answers, Has.Count.EqualTo(1));
        }

        [Test]
        public void AReplyOnAChannelNobodyAskedOnIsNotTheRegionsToHandle()
        {
            Begin();

            Assert.That(m_registry.TryHandleReply(Agent, Object, -12345, "Allow"), Is.False);
            Assert.That(m_registry.TryHandleReply(Agent, Object, 0, "Allow"), Is.False);
            Assert.That(m_answers, Is.Empty);
        }

        [Test]
        public void AReplyFromAnotherAvatarOrForAnotherObjectIsDroppedAndTheQuestionStaysOpen()
        {
            int channel = Begin();

            Assert.That(m_registry.TryHandleReply(UUID.Random(), Object, channel, "Allow"), Is.True);
            Assert.That(m_registry.TryHandleReply(Agent, UUID.Random(), channel, "Allow"), Is.True);

            Assert.That(m_answers, Is.Empty);
            Assert.That(m_registry.PendingCount, Is.EqualTo(1));
            Assert.That(m_registry.TryHandleReply(Agent, Object, channel, "Deny"), Is.True);
            Assert.That(m_answers, Is.EqualTo(new[] { "Deny" }));
        }

        [Test]
        public void ANewRequestOfTheSameScriptReplacesTheOldOneAndTheOldChannelIsDropped()
        {
            int first = Begin();
            int second = Begin();

            Assert.That(m_registry.PendingCount, Is.EqualTo(1));
            Assert.That(m_registry.TryHandleReply(Agent, Object, first, "Allow"), Is.True, "dropped");
            Assert.That(m_answers, Is.Empty);
            Assert.That(m_registry.TryHandleReply(Agent, Object, second, "Allow"), Is.True);
            Assert.That(m_answers, Is.EqualTo(new[] { "Allow" }));
        }

        [Test]
        public void TwoScriptsEachHaveTheirOwnQuestion()
        {
            UUID otherItem = UUID.Random();
            UUID otherObject = UUID.Random();
            int a = Begin();
            int b = Begin(item: otherItem, obj: otherObject);

            Assert.That(m_registry.PendingCount, Is.EqualTo(2));
            Assert.That(m_registry.TryHandleReply(Agent, otherObject, b, "Allow"), Is.True);
            Assert.That(m_registry.PendingCount, Is.EqualTo(1));
            Assert.That(m_registry.TryHandleReply(Agent, Object, a, "Deny"), Is.True);
            Assert.That(m_answers, Is.EqualTo(new[] { "Allow", "Deny" }));
        }

        [Test]
        public void CancelAScriptsQuestionAndTheLaterReplyIsDropped()
        {
            int channel = Begin();

            m_registry.Cancel(Item);

            Assert.That(m_registry.PendingCount, Is.EqualTo(0));
            Assert.That(m_registry.TryHandleReply(Agent, Object, channel, "Allow"), Is.True);
            Assert.That(m_answers, Is.Empty);
        }

        [Test]
        public void AnAvatarWhoLeavesTakesHerQuestionsWithHer()
        {
            int mine = Begin();
            int theirs = Begin(item: UUID.Random(), obj: UUID.Random(), agent: UUID.Random());

            m_registry.CancelForAgent(Agent);

            Assert.That(m_registry.PendingCount, Is.EqualTo(1));
            Assert.That(m_registry.TryHandleReply(Agent, Object, mine, "Allow"), Is.True);
            Assert.That(m_answers, Is.Empty);
            Assert.That(theirs, Is.Not.EqualTo(mine));
        }

        [Test]
        public void AQuestionOfAnObjectThatIsGoneIsSweptWhenTheNextIsAsked()
        {
            Begin(item: UUID.Random(), obj: UUID.Random());
            m_valid = false;

            Begin(item: UUID.Random(), obj: UUID.Random());

            Assert.That(m_registry.PendingCount, Is.EqualTo(1), "the first was not valid any more and was dropped");
        }

        [Test]
        public void TheDroppedChannelsAreRememberedOnlyUpToABound()
        {
            int first = Begin();
            for (int i = 0; i < 5000; i++)
                Begin();   // each replaces the one before: 5000 channels retired

            Assert.That(m_registry.RetiredCount, Is.LessThanOrEqualTo(1024), "the memory of old channels is bounded");
            Assert.That(m_registry.TryHandleReply(Agent, Object, first, "Allow"), Is.False, "a channel forgotten long ago is chat again: nobody can guess one, and it grants nothing");
            Assert.That(m_answers, Is.Empty);
        }

        [Test]
        public void AFailingAnswerDoesNotLeaveTheQuestionOpen()
        {
            int channel = m_registry.Begin(Item, Object, Agent, () => true, label => throw new System.InvalidOperationException("a script engine in trouble"));

            Assert.That(m_registry.TryHandleReply(Agent, Object, channel, "Allow"), Is.True, "the reply is still the region's");
            Assert.That(m_registry.PendingCount, Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- the packet handler

        private Scene m_scene;
        private LLClientView m_view;
        private readonly List<OSChatMessage> m_chat = new List<OSChatMessage>();

        private void BuildView()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            m_view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            typeof(LLClientView).GetField("m_agentId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_view, Agent);
            typeof(LLClientView).GetField("m_sessionId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_view, Session);
            typeof(LLClientView).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_view, m_scene);
            m_chat.Clear();
            m_view.OnChatFromClient += (sender, chat) => m_chat.Add(chat);
        }

        private bool Handle(UUID agent, UUID session, UUID obj, int channel, string label)
        {
            return Handle(agent, session, obj, channel, Utils.StringToBytes(label));
        }

        private bool Handle(UUID agent, UUID session, UUID obj, int channel, byte[] label)
        {
            ScriptDialogReplyPacket packet = new ScriptDialogReplyPacket();
            packet.AgentData.AgentID = agent;
            packet.AgentData.SessionID = session;
            packet.Data.ObjectID = obj;
            packet.Data.ChatChannel = channel;
            packet.Data.ButtonIndex = 0;
            packet.Data.ButtonLabel = label;
            return (bool)typeof(LLClientView).GetMethod("HandlerScriptDialogReply", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(m_view, new object[] { m_view, packet });
        }

        [Test]
        public void AReplyThatAnswersAPendingConsentIsNotChatAndNoListenerHearsIt()
        {
            BuildView();
            try
            {
                List<string> answers = new List<string>();
                int channel = m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => answers.Add(label));

                Assert.That(Handle(Agent, Session, Object, channel, "Allow"), Is.True);

                Assert.That(answers, Is.EqualTo(new[] { "Allow" }));
                Assert.That(m_chat, Is.Empty, "consumed before it became chat: a listener on that channel hears nothing");
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }

        [Test]
        public void AReplyThatIsDroppedIsNotChatEither()
        {
            BuildView();
            try
            {
                List<string> answers = new List<string>();
                int channel = m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => answers.Add(label));

                Handle(Agent, Session, UUID.Random(), channel, "Allow");   // another object
                Assert.That(m_scene.ScriptConsents.PendingCount, Is.EqualTo(1));
                m_scene.ScriptConsents.Cancel(Item);
                Handle(Agent, Session, Object, channel, "Allow");           // after the request was replaced

                Assert.That(answers, Is.Empty);
                Assert.That(m_chat, Is.Empty);
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }

        [Test]
        public void AReplyThatAnswersNoConsentIsChatAsEver()
        {
            BuildView();
            try
            {
                m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => { });

                Handle(Agent, Session, Object, 4711, "Yes");

                Assert.That(m_chat, Has.Count.EqualTo(1));
                Assert.That(m_chat[0].Channel, Is.EqualTo(4711));
                Assert.That(m_chat[0].Message, Is.EqualTo("Yes"));
                Assert.That(m_chat[0].SenderUUID, Is.EqualTo(Agent));
                Assert.That(m_scene.ScriptConsents.PendingCount, Is.EqualTo(1));
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }


        [TestCase("Allow\0")]
        [TestCase("Allow\0\0\0")]
        public void AViewersLabelWithItsTerminatingNulIsTheLabel(string sent)
        {
            BuildView();
            try
            {
                List<string> answers = new List<string>();
                int channel = m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => answers.Add(label));

                Handle(Agent, Session, Object, channel, System.Text.Encoding.UTF8.GetBytes(sent));

                Assert.That(answers, Is.EqualTo(new[] { "Allow" }), "the label as real viewers send it, with its NUL, is the button's name");
                Assert.That(m_chat, Is.Empty);
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }

        [Test]
        public void ChatOnTheChannelThroughTheChatPacketIsChatAndAnswersNothing()
        {
            BuildView();
            try
            {
                List<string> answers = new List<string>();
                int channel = m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => answers.Add(label));
                ChatFromViewerPacket packet = new ChatFromViewerPacket();
                packet.AgentData.AgentID = Agent;
                packet.AgentData.SessionID = Session;
                packet.ChatData.Channel = channel;
                packet.ChatData.Message = System.Text.Encoding.UTF8.GetBytes("Allow\0");
                packet.ChatData.Type = (byte)ChatTypeEnum.Say;

                typeof(LLClientView).GetMethod("HandleChatFromViewer", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(m_view, new object[] { m_view, packet });

                Assert.That(answers, Is.Empty);
                Assert.That(m_chat, Has.Count.EqualTo(1));
                Assert.That(m_scene.ScriptConsents.PendingCount, Is.EqualTo(1));
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }

        [Test]
        public void NoMoreThanSixteenConsentsWaitOnOneAvatarAndTheOldestGoFirst()
        {
            List<(UUID Item, int Channel)> asked = new List<(UUID, int)>();
            for (int i = 0; i < 40; i++)
            {
                UUID item = UUID.Random();
                asked.Add((item, Begin(item: item)));
            }
            int other = Begin(item: UUID.Random(), agent: UUID.Random());

            Assert.That(m_registry.PendingCount, Is.EqualTo(16 + 1), "sixteen for one avatar and the other avatar's own");
            Assert.That(m_registry.TryHandleReply(Agent, Object, asked[0].Channel, "Allow"), Is.True, "dropped");
            Assert.That(m_registry.TryHandleReply(Agent, Object, asked[39].Channel, "Allow"), Is.True);
            Assert.That(m_answers, Is.EqualTo(new[] { "Allow" }), "only the newest was answered");
            Assert.That(other, Is.LessThan(0));
        }

        [Test]
        public void AReplyThatNamesAnotherAgentOrSessionChangesNothingAndIsNotRead()
        {
            BuildView();
            try
            {
                List<string> answers = new List<string>();
                int channel = m_scene.ScriptConsents.Begin(Item, Object, Agent, () => true, label => answers.Add(label));

                Handle(UUID.Random(), Session, Object, channel, "Allow");
                Handle(Agent, UUID.Random(), Object, channel, "Allow");

                Assert.That(answers, Is.Empty);
                Assert.That(m_chat, Is.Empty);
                Assert.That(m_scene.ScriptConsents.PendingCount, Is.EqualTo(1));
            }
            finally
            {
                SceneHelper.TearDownScene(m_scene);
            }
        }
    }
}
