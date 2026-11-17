using System.Collections.Generic;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// An agent activates a group they are in, or none (brief 38 review, item 5). The packet handler fired the activation event for any group id, and the
    /// presence set it on every attachment it wears (so a stranger could mark their attachments with a group they are not in).
    /// </summary>
    [TestFixture]
    public class GroupActivationTests
    {
        private readonly UUID m_mine = UUID.Random();
        private readonly UUID m_notMine = UUID.Random();

        private MockClientAPI Client()
        {
            return new MockClientAPI { AgentId = UUID.Random(), MemberOfGroups = new HashSet<UUID> { m_mine } };
        }

        [Test]
        public void AGroupTheAgentIsInMayBeActivated()
        {
            Assert.That(ScenePresence.MayActivateGroup(Client(), m_mine), Is.True);
        }

        [Test]
        public void NoGroupAtAllMayBeActivatedToClearTheActiveGroup()
        {
            Assert.That(ScenePresence.MayActivateGroup(Client(), UUID.Zero), Is.True);
        }

        [Test]
        public void AGroupTheAgentIsNotInMayNot()
        {
            Assert.That(ScenePresence.MayActivateGroup(Client(), m_notMine), Is.False);
        }
    }
}
