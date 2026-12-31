using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A message to somebody who is not logged in goes to the offline store. An account with no session row, one that has never logged in, is such a somebody and nothing is logged as an error; a lookup that was not
    /// answered, and a recipient that is no account, are logged.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MessageTransferOfflineRecipientTests
    {
        private sealed class Probe : MessageTransferModule
        {
            public void Use(Scene scene) { m_Scenes.Add(scene); }

            protected override void SendGridInstantMessageViaXMLRPC(GridInstantMessage im, MessageResultNotification result)
            {
                SendGridInstantMessageViaXMLRPCAsync(im, result, 0, 0);
            }
        }

        private sealed class Users : UserProfileManager
        {
            public Users(IUserDataPlugin plugin) : base(null) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private Scene m_scene;
        private Probe m_transfer;
        private FailableUserStore m_store;
        private List<GridInstantMessage> m_undelivered;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9395, 1000, 1000);
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            m_store = store;
            ((TestCommunicationsManager)m_scene.CommsManager).UseUserService(new Users(plugin));
            m_transfer = new Probe();
            m_transfer.Use(m_scene);
            m_undelivered = new List<GridInstantMessage>();
            m_transfer.OnUndeliveredMessage += im => m_undelivered.Add(im);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private UUID Account()
        {
            UUID id = UUID.Random();
            m_store.Accounts[id] = new UserProfileData { ID = id, FirstName = "Ada", SurName = "Resident" };
            return id;
        }

        /// <summary>Sends a message to the recipient and answers the errors logged by it; the message must have gone to the offline store.</summary>
        private IList<string> SendTo(UUID recipient)
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                m_transfer.SendInstantMessage(new GridInstantMessage { fromAgentID = UUID.Random().Guid, toAgentID = recipient.Guid, message = "hello", dialog = (byte)InstantMessageDialog.MessageFromAgent, offline = 1 }, _ => { });

                Assert.That(m_undelivered, Has.Count.EqualTo(1), "kept by the offline store");
                return log.Messages.Where(message => message.Contains("[GRID INSTANT MESSAGE]")).ToList();
            }
        }

        [Test]
        public void AnAccountThatHasNeverLoggedInIsOfflineAndNoErrorIsLogged()
        {
            Assert.That(SendTo(Account()), Is.Empty);
        }

        [Test]
        public void AnAgentLookupThatIsNotAnsweredIsLogged()
        {
            UUID recipient = Account();
            m_store.FailAgents = true;

            Assert.That(SendTo(recipient), Has.Some.Contains("lookup failed"));
        }

        [Test]
        public void ARecipientThatIsNoAccountIsLogged()
        {
            Assert.That(SendTo(UUID.Random()), Has.Some.Contains("no such account"));
        }

        [Test]
        public void ARecipientWhoHasLoggedOutCostsTheLookupOfTheAgentAndNoMore()
        {
            UUID recipient = Account();
            m_store.Agents[recipient] = new UserAgentData { ProfileID = recipient, AgentOnline = false, Handle = 1 };
            lock (m_store.Calls)
                m_store.Calls.Clear();

            Assert.That(SendTo(recipient), Is.Empty);

            Assert.That(m_store.Calls.Where(call => call.StartsWith("Read") || call.StartsWith("Get")), Has.Exactly(1).Items);
        }
    }
}
