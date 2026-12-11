using System;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="UserProfileManager.AddUser(string, string, string, string, uint, uint, UUID, bool, out bool, out NameVerdict)"/> and the claim of the name it makes (handoff brief 62, part B review): the failure
    /// of the release must not hide the failure that made it necessary, and a database without core upgrade 20 must give the same neutral failure with one hint in the log, not a raw database exception.
    /// </summary>
    [TestFixture]
    public class UserProfileManagerNamePolicyTests
    {
        /// <summary>A user data plugin that stores one profile in memory (or pretends to, as the user data layer swallows a failed write) and answers nothing else.</summary>
        public class OneProfile : DispatchProxy
        {
            public UserProfileData Stored;
            public bool StoreProfile = true;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "AddNewUserProfile":
                        if (StoreProfile)
                            Stored = (UserProfileData)args[0];
                        return null;
                    case "GetUserByUUID":
                    case "ReadUserByUUID":
                        return Stored != null && Stored.ID == (UUID)args[0] ? Stored : null;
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

        private static (Users Users, OneProfile Plugin, MemoryNameStore Store) Make()
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, OneProfile>();
            MemoryNameStore store = new MemoryNameStore();
            Users users = new Users(plugin) { Names = new NameGuard(store, new NamePolicySettings { Mode = ConfusablesMode.Refuse }) };
            return (users, (OneProfile)(object)plugin, store);
        }

        [Test]
        public void AFailedReleaseDoesNotHideTheFailureThatMadeItNecessary()
        {
            // The account is stored and then the creation throws (here: no inventory provider is registered in a unit test). The claim is released in the catch; the database is away, so that throws too.
            (Users users, _, MemoryNameStore store) = Make();
            store.ReleaseFails = true;

            using (Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.Warn))
            {
                Exception thrown = Assert.Catch(() => users.AddUser("Alice", "Jones", "a password of length", "a@example.org", 1000, 1000, UUID.Random(), false, out _, out _));

                Assert.That(thrown, Is.Not.InstanceOf<TimeoutException>(), "the exception of the release is not the one that comes out: " + thrown);
                Assert.That(store.ReleaseCalls, Is.GreaterThan(0), "the release was tried");
                Assert.That(log.Events.Select(e => e.RenderedMessage), Has.Some.Contain("could not be released").And.None.Contain("Alice").And.None.Contain("Jones"), "logged, with no name");
            }
        }

        [Test]
        public void AFailedReleaseOfAnAccountThatWasNotStoredIsAFailedCreationNotAnException()
        {
            (Users users, OneProfile plugin, MemoryNameStore store) = Make();
            plugin.StoreProfile = false;   // the user data layer swallowed a failed write: the account is not there
            store.ReleaseFails = true;

            UUID made = users.AddUser("Alice", "Jones", "a password of length", "a@example.org", 1000, 1000, UUID.Random(), false, out _, out NameVerdict refusal);

            Assert.That(made, Is.EqualTo(UUID.Zero));
            Assert.That(refusal, Is.EqualTo(NameVerdict.Allowed), "not a refusal of the name: the same failure as any account that could not be stored");
            Assert.That(store.ReleaseCalls, Is.EqualTo(1), "tried once, not again in the catch");
        }

        [Test]
        public void ADatabaseWithoutCoreUpgrade20IsTheNeutralFailureWithOneHintInTheLogAndNotARawException()
        {
            (Users users, _, MemoryNameStore store) = Make();
            store.ClaimsFail = true;

            using (Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.Error))
            {
                UUID made = UUID.Zero;
                Assert.DoesNotThrow(() => made = users.AddUser("Alice", "Jones", "a password of length", "a@example.org", 1000, 1000, UUID.Random(), false, out _, out NameVerdict refusal));

                Assert.That(made, Is.EqualTo(UUID.Zero), "no account is made that the policy could not check");
                string[] hints = log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains("hc-database --upgrade --type core", StringComparison.Ordinal)).ToArray();
                Assert.That(hints, Has.Length.EqualTo(1), "one hint, as the group path gives");
                Assert.That(hints[0], Does.Not.Contain("Alice").And.Not.Contain("Jones").And.Not.Contain("name_skeletons"), "no name and no statement");
            }
        }

        [Test]
        public void ThePolicyOffNeverTouchesTheNameTables()
        {
            (Users users, OneProfile plugin, MemoryNameStore store) = Make();
            plugin.StoreProfile = false;   // no account is stored, so nothing after it (the inventory) is reached in a unit test
            users.Names = new NameGuard(store, new NamePolicySettings { Mode = ConfusablesMode.Off });
            store.ClaimsFail = true;
            store.ReleaseFails = true;

            Assert.DoesNotThrow(() => users.AddUser("Alice", "Jones", "a password of length", "a@example.org", 1000, 1000, UUID.Random(), false, out _, out _));
            Assert.That(store.ReleaseCalls, Is.EqualTo(0));
        }
    }
}
