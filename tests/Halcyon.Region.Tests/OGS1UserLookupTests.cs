using System;
using System.Collections;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Region.Communications.OGS1;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the region's user data plugin makes of the user server's answer to <c>get_user_by_uuid</c> when it must tell "no such account" from "could not be asked" (<see cref="OGS1UserDataPlugin.ReadUserByUUID"/>,
    /// ): only <c>unknown_user</c> is a no; a call that failed, a fault, any other error and an empty answer are thrown.
    /// </summary>
    [TestFixture]
    public class OGS1UserLookupTests
    {
        private sealed class Plugin : OGS1UserDataPlugin
        {
            public Func<Hashtable> Answer;
            public Func<Hashtable> NameAnswer;
            public Func<Hashtable> AgentAnswer;

            public Plugin() : base(null, null) { }

            protected override Hashtable AskForUserByUuid(UUID avatarID) { return Answer(); }

            protected override Hashtable AskForUserByName(string name) { return NameAnswer(); }

            protected override Hashtable AskForAgentByUuid(UUID userId) { return AgentAnswer(); }
        }

        private static Hashtable Error(string kind) { return new Hashtable { ["error_type"] = kind, ["error_desc"] = "x" }; }

        private static Hashtable Profile(UUID id)
        {
            return new Hashtable
            {
                ["firstname"] = "Ada", ["lastname"] = "Resident", ["uuid"] = id.ToString(), ["profile_created"] = "1", ["server_inventory"] = "", ["server_asset"] = "",
                ["profile_firstlife_about"] = "", ["profile_firstlife_image"] = UUID.Zero.ToString(), ["profile_about"] = "", ["profile_image"] = UUID.Zero.ToString(), ["profile_lastlogin"] = "0",
                ["home_region"] = "0", ["home_coordinates_x"] = "1", ["home_coordinates_y"] = "1", ["home_coordinates_z"] = "1", ["home_look_x"] = "1", ["home_look_y"] = "1", ["home_look_z"] = "1",
            };
        }

        [Test]
        public void UnknownUserIsTheOnlyAnswerThatIsANo()
        {
            Plugin plugin = new Plugin { Answer = () => Error("unknown_user") };

            Assert.That(plugin.ReadUserByUUID(UUID.Random()), Is.Null);
        }

        [TestCase("lookup_failed")]
        [TestCase("access_denied")]
        [TestCase("something_else")]
        public void AnyOtherErrorIsAFailureAndIsThrown(string kind)
        {
            Plugin plugin = new Plugin { Answer = () => Error(kind) };

            Assert.That(() => plugin.ReadUserByUUID(UUID.Random()), Throws.InvalidOperationException);
        }

        [Test]
        public void ACallThatFailedIsThrown()
        {
            Plugin plugin = new Plugin { Answer = () => throw new System.Net.WebException("timed out") };

            Assert.That(() => plugin.ReadUserByUUID(UUID.Random()), Throws.TypeOf<System.Net.WebException>());
        }

        [Test]
        public void NoAnswerAtAllIsAFailure()
        {
            Plugin plugin = new Plugin { Answer = () => null };

            Assert.That(() => plugin.ReadUserByUUID(UUID.Random()), Throws.InvalidOperationException);
        }

        [Test]
        public void AProfileIsRead()
        {
            UUID id = UUID.Random();
            Plugin plugin = new Plugin { Answer = () => Profile(id) };

            UserProfileData read = plugin.ReadUserByUUID(id);

            Assert.That(read, Is.Not.Null);
            Assert.That(read.ID, Is.EqualTo(id));
        }

        [Test]
        public void ALookupByNameTellsAMissingAccountFromAFailureAsALookupByIdDoes()
        {
            Assert.That(new Plugin { NameAnswer = () => Error("unknown_user") }.ReadUserByName("Ada", "Resident"), Is.Null, "only unknown_user is a no");

            foreach (string kind in new[] { "lookup_failed", "access_denied", "something_else" })
                Assert.That(() => new Plugin { NameAnswer = () => Error(kind) }.ReadUserByName("Ada", "Resident"), Throws.InvalidOperationException, kind);

            Assert.That(() => new Plugin { NameAnswer = () => throw new System.Net.WebException("timed out") }.ReadUserByName("Ada", "Resident"), Throws.TypeOf<System.Net.WebException>());
            Assert.That(() => new Plugin { NameAnswer = () => null }.ReadUserByName("Ada", "Resident"), Throws.InvalidOperationException, "no answer at all is a failure");
        }

        [Test]
        public void ALookupOfAnAgentTellsNoSessionRowFromAFailure()
        {
            Assert.That(new Plugin { AgentAnswer = () => Error("unknown_user") }.ReadAgentByUUID(UUID.Random()), Is.Null, "no row");

            foreach (string kind in new[] { "lookup_failed", "access_denied" })
                Assert.That(() => new Plugin { AgentAnswer = () => Error(kind) }.ReadAgentByUUID(UUID.Random()), Throws.InvalidOperationException, kind);

            Assert.That(() => new Plugin { AgentAnswer = () => throw new System.Net.WebException("timed out") }.ReadAgentByUUID(UUID.Random()), Throws.TypeOf<System.Net.WebException>());
            Assert.That(new Plugin { AgentAnswer = () => Error("lookup_failed") }.GetAgentByUUID(UUID.Random()), Is.Null, "the nullable call says null to all of them");

            UUID session = UUID.Random();
            Hashtable row = new Hashtable { ["handle"] = "7", ["sessionid"] = session.ToString(), ["agent_online"] = "TRUE" };
            UserAgentData read = new Plugin { AgentAnswer = () => row }.ReadAgentByUUID(UUID.Random());

            Assert.That((read.Handle, read.SessionID, read.AgentOnline), Is.EqualTo((7UL, session, true)));
        }

        [Test]
        public void AProfileIsReadByName()
        {
            UUID id = UUID.Random();

            UserProfileData read = new Plugin { NameAnswer = () => Profile(id) }.ReadUserByName("Ada", "Resident");

            Assert.That(read.ID, Is.EqualTo(id));
        }
    }
}
