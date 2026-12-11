using System;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="UserProfileManager.LookUpUserProfile"/> (brief 123 item A5, fix 2): a null that is an answer ("there is no such account") is told from one that is not (the store or the user server could not
    /// be asked). A region remembers an owner as unknown only on the first.
    /// </summary>
    [TestFixture]
    public class UserProfileLookupTests
    {
        public class Store : DispatchProxy
        {
            public UserProfileData Account;
            public bool Fail;
            public int Reads;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "ReadUserByUUID":
                        Reads++;
                        if (Fail)
                            throw new System.IO.IOException("the user server could not be reached");
                        return Account != null && Account.ID == (UUID)args[0] ? Account : null;
                    case "GetUserByUUID":
                        return Account != null && Account.ID == (UUID)args[0] ? Account : null;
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

        private static (Users Users, Store Store) Make()
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Store>();
            return (new Users(plugin), (Store)(object)plugin);
        }

        [Test]
        public void AnAccountTheStoreHasIsFoundAndAnswered()
        {
            (Users users, Store store) = Make();
            UUID id = UUID.Random();
            store.Account = new UserProfileData { ID = id, FirstName = "Ada", SurName = "Resident" };

            UserProfileData profile = users.LookUpUserProfile(id, out bool answered);

            Assert.That(profile, Is.Not.Null);
            Assert.That(profile.ID, Is.EqualTo(id));
            Assert.That(answered, Is.True);
        }

        [Test]
        public void AnAccountTheStoreSaysItDoesNotHaveIsAnAnsweredNull()
        {
            (Users users, Store store) = Make();

            UserProfileData profile = users.LookUpUserProfile(UUID.Random(), out bool answered);

            Assert.That(profile, Is.Null);
            Assert.That(answered, Is.True, "no such account is an answer");
        }

        [Test]
        public void ALookupTheStoreCouldNotAnswerIsANullThatIsNoAnswerAndIsAskedAgain()
        {
            (Users users, Store store) = Make();
            UUID id = UUID.Random();
            store.Fail = true;

            UserProfileData profile = users.LookUpUserProfile(id, out bool answered);
            Assert.That(profile, Is.Null);
            Assert.That(answered, Is.False, "a failed read is not an answer");

            store.Fail = false;
            store.Account = new UserProfileData { ID = id, FirstName = "Ada", SurName = "Resident" };
            profile = users.LookUpUserProfile(id, out answered);
            Assert.That(profile, Is.Not.Null, "nothing was kept of the failure: the next lookup reads again");
            Assert.That(answered, Is.True);
        }

        [Test]
        public void AnAccountThatWasReadIsKeptAndTheNextLookupDoesNotReadAgain()
        {
            (Users users, Store store) = Make();
            UUID id = UUID.Random();
            store.Account = new UserProfileData { ID = id, FirstName = "Ada", SurName = "Resident" };
            users.LookUpUserProfile(id, out _);
            int reads = store.Reads;

            UserProfileData profile = users.LookUpUserProfile(id, out bool answered);

            Assert.That(profile, Is.Not.Null);
            Assert.That(answered, Is.True);
            Assert.That(store.Reads, Is.EqualTo(reads), "answered from the cache the read filled");
        }

        [Test]
        public void ATemporaryProfileIsFoundWithoutTheStore()
        {
            (Users users, Store store) = Make();
            UUID id = UUID.Random();
            users.AddTemporaryUserProfile(new UserProfileData { ID = id, FirstName = "Bot", SurName = "Resident" });
            store.Fail = true;

            UserProfileData profile = users.LookUpUserProfile(id, out bool answered);

            Assert.That(profile, Is.Not.Null);
            Assert.That(answered, Is.True);
            Assert.That(store.Reads, Is.EqualTo(0));
        }

        [Test]
        public void NoUserAtAllIsAnAnsweredNull()
        {
            (Users users, _) = Make();

            Assert.That(users.LookUpUserProfile(UUID.Zero, out bool answered), Is.Null);
            Assert.That(answered, Is.True);
        }
    }
}
