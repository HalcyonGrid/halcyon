using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Writing where an agent is goes to the data layer as one conditional update that names the session (<see cref="UserProfileManager.UpdateAgentLocation"/>), and says whether the session was still the
    /// agent's current one. The agent row is never written whole for it.
    /// </summary>
    [TestFixture]
    public class LocationSessionTests
    {
        /// <summary>A user data plugin whose agent has one current session; it records every conditional update and refuses any whole-row write.</summary>
        public class Store : DispatchProxy
        {
            public UUID Current;
            public bool Fails;
            public readonly List<(UUID Session, UUID Region, ulong Handle, bool Online)> Calls = new List<(UUID, UUID, ulong, bool)>();
            public int WholeRowWrites;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "UpdateAgentLocation":
                        if (Fails)
                            throw new InvalidOperationException("the database is down");
                        Calls.Add(((UUID)args[1], (UUID)args[2], (ulong)args[3], (bool)args[4]));
                        return (UUID)args[1] == Current;
                    case "AddNewUserAgent":
                        WholeRowWrites++;
                        return null;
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

        private static (Users Users, Store Store) Make(UUID current)
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Store>();
            Store store = (Store)(object)plugin;
            store.Current = current;
            return (new Users(plugin), store);
        }

        [Test]
        public void TheCurrentSessionIsWrittenAndSaysSo()
        {
            UUID session = UUID.Random(), region = UUID.Random();
            var (users, store) = Make(session);

            bool matched = users.UpdateAgentLocation(UUID.Random(), session, region, 1099511628032000UL, true);

            Assert.That(matched, Is.True);
            Assert.That(store.Calls, Is.EqualTo(new[] { (session, region, 1099511628032000UL, true) }));
            Assert.That(store.WholeRowWrites, Is.EqualTo(0));
        }

        [Test]
        public void AnOldSessionMatchesNothingAndSaysSo()
        {
            var (users, store) = Make(UUID.Random());

            Assert.That(users.UpdateAgentLocation(UUID.Random(), UUID.Random(), UUID.Random(), 5, false), Is.False);
            Assert.That(store.Calls, Has.Count.EqualTo(1));
            Assert.That(store.WholeRowWrites, Is.EqualTo(0));
        }

        [Test]
        public void AStatementThatCouldNotBeRunIsNotTakenForNoMatch()
        {
            var (users, store) = Make(UUID.Random());
            store.Fails = true;

            Assert.That(() => users.UpdateAgentLocation(UUID.Random(), UUID.Random(), UUID.Random(), 5, true), Throws.InstanceOf<InvalidOperationException>());
        }
    }
}
