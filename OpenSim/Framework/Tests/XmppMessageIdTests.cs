using NUnit.Framework;
using OpenSim.Framework.Communications.XMPP;

namespace OpenSim.Framework.Tests
{
    /// <summary>The ids an XMPP stanza made here carries say Halcyon (ADR 0039); they are opaque to every reader, and unique.</summary>
    [TestFixture]
    public class XmppMessageIdTests
    {
        [Test]
        public void AStanzaIdStartsWithHalcyonAndIsUniquePerStanza()
        {
            var first = new XmppMessageStanza("a@example.org", "b@example.org", XmppMessageType.chat, "hello");
            var second = new XmppMessageStanza("a@example.org", "b@example.org", XmppMessageType.chat, "hello");

            Assert.That(first.MessageId, Does.StartWith("Halcyon_"));
            Assert.That(second.MessageId, Is.Not.EqualTo(first.MessageId));
        }
    }
}
