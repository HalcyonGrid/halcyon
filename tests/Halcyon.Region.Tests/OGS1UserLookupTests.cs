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
    /// brief 123 item A5, fix 2): only <c>unknown_user</c> is a no; a call that failed, a fault, any other error and an empty answer are thrown.
    /// </summary>
    [TestFixture]
    public class OGS1UserLookupTests
    {
        private sealed class Plugin : OGS1UserDataPlugin
        {
            public Func<Hashtable> Answer;

            public Plugin() : base(null, null) { }

            protected override Hashtable AskForUserByUuid(UUID avatarID) { return Answer(); }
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
    }
}
