using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="TestGridData.EnsureFriends"/> reports what was stored (handoff brief 59 review): the user data layer logs and swallows a plugin's
    /// failure to write a friend row, so the call returning is no proof the friendship is there.
    /// </summary>
    [TestFixture]
    public class TestGridDataFriendsTests
    {
        /// <summary>A user data plugin that keeps friend rows in memory and can be made to fail the write; every other call answers nothing.</summary>
        public class FriendStore : DispatchProxy
        {
            public List<FriendListItem> Rows = new List<FriendListItem>();
            public bool FailWrites;
            public bool DropSecondRow;
            public int Writes;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "AddNewUserFriend":
                        Writes++;
                        if (FailWrites)
                            throw new InvalidOperationException("the database is down");
                        UUID owner = (UUID)args[0], friend = (UUID)args[1];
                        uint perms = (uint)args[2];
                        Rows.Add(new FriendListItem { FriendListOwnerID = owner.Guid, FriendID = friend.Guid, FriendListOwnerPerms = perms, FriendPerms = perms });
                        if (!DropSecondRow)
                            Rows.Add(new FriendListItem { FriendListOwnerID = friend.Guid, FriendID = owner.Guid, FriendListOwnerPerms = perms, FriendPerms = perms });
                        return null;
                    case "GetUserFriendList":
                        UUID of = (UUID)args[0];
                        return Rows.Where(r => r.FriendListOwnerID == of.Guid).ToList();
                    default:
                        return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
                }
            }
        }

        private sealed class Users : UserProfileManager
        {
            public Users(IUserDataPlugin plugin) : base(null) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static (Users Users, FriendStore Store) Make()
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, FriendStore>();
            return (new Users(plugin), (FriendStore)(object)plugin);
        }

        [Test]
        public void AFriendshipThatWasStoredIsReportedMadeAndASecondCallMakesNone()
        {
            var (users, store) = Make();
            UUID a = UUID.Random(), b = UUID.Random();

            Assert.That(TestGridData.EnsureFriends(users, a, b), Is.True);
            Assert.That(TestGridData.EnsureFriends(users, a, b), Is.False);
            Assert.That(store.Writes, Is.EqualTo(1));
        }

        [Test]
        public void AWriteThatFailedIsNotReportedMade()
        {
            var (users, store) = Make();
            store.FailWrites = true;

            Assert.That(() => TestGridData.EnsureFriends(users, UUID.Random(), UUID.Random()), Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("not stored"));
        }

        [Test]
        public void AFriendshipOnlyHalfStoredIsNotReportedMadeEither()
        {
            var (users, store) = Make();
            store.DropSecondRow = true;

            Assert.That(() => TestGridData.EnsureFriends(users, UUID.Random(), UUID.Random()), Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("not stored"));
        }
    }
}
