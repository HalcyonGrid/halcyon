using System.Collections;
using System.Net;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Grid.UserServer.Modules;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>get_user_by_uuid</c> (brief 123 item A5, fix 2): the user server answers <c>unknown_user</c> only when the account is not there. A read of the store that failed is answered <c>lookup_failed</c>, so that
    /// a region does not remember an owner it could not look up as one that does not exist (it refuses every crossing of the owner's objects for a minute when it does).
    /// </summary>
    [TestFixture]
    public class UserLookupAnswerTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private sealed class Accounts : UserDataBaseService
        {
            public UserProfileData Found;
            public bool Answered = true;

            public Accounts() : base(null, UserDataCaching.UserServer(0)) { }

            public override UserProfileData LookUpUserProfile(UUID uuid, out bool answered)
            {
                answered = Answered;
                return Answered ? Found : null;
            }
        }

        private static XmlRpcRequest Ask(UUID id)
        {
            return new XmlRpcRequest("get_user_by_uuid", new object[] { new Hashtable { ["avatar_uuid"] = id.ToString() } });
        }

        [Test]
        public void AMissingAccountIsAnUnknownUser()
        {
            UserManager manager = new UserManager(new Accounts());

            Hashtable answer = (Hashtable)manager.XmlRPCGetUserMethodUUID(Ask(UUID.Random()), Remote).Value;

            Assert.That(answer["error_type"], Is.EqualTo("unknown_user"));
        }

        [Test]
        public void ALookupThatCouldNotBeMadeIsNotAnUnknownUser()
        {
            UserManager manager = new UserManager(new Accounts { Answered = false });

            Hashtable answer = (Hashtable)manager.XmlRPCGetUserMethodUUID(Ask(UUID.Random()), Remote).Value;

            Assert.That(answer["error_type"], Is.EqualTo("lookup_failed"));
        }

        [Test]
        public void ABadIdIsAnUnknownUser()
        {
            UserManager manager = new UserManager(new Accounts());

            Hashtable answer = (Hashtable)manager.XmlRPCGetUserMethodUUID(new XmlRpcRequest("get_user_by_uuid", new object[] { new Hashtable { ["avatar_uuid"] = "not an id" } }), Remote).Value;

            Assert.That(answer["error_type"], Is.EqualTo("unknown_user"));
        }
    }
}
