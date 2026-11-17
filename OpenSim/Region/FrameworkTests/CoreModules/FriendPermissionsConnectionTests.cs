using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim.Region.OptionalModules.Avatar.FriendPermissions;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// Where the friend permissions module writes (ADR 0040): a grid region has no <c>[StandAlone] user_source</c> any more, so with no
    /// <c>[UserService] ConnectionString</c> it takes the core database every grid region already has.
    /// </summary>
    [TestFixture]
    public class FriendPermissionsConnectionTests
    {
        private static IConfigSource Source(string userServiceString, string coreString)
        {
            IConfigSource source = new ConfigSource();
            if (userServiceString != null)
                source.AddConfig("UserService").Set("ConnectionString", userServiceString);
            if (coreString != null)
                source.AddConfig("Startup").Set("core_connection_string", coreString);
            return source;
        }

        [Test]
        public void TheCoreDatabaseIsUsedWhenNothingElseIsSet()
        {
            Assert.That(FriendPermissionsModule.ConnectionStringFrom(Source(null, "Server=core;Database=halcyon")), Is.EqualTo("Server=core;Database=halcyon"));
        }

        [Test]
        public void AnEmptyUserServiceStringFallsBackToTheCoreDatabase()
        {
            Assert.That(FriendPermissionsModule.ConnectionStringFrom(Source("", "Server=core")), Is.EqualTo("Server=core"));
        }

        [Test]
        public void AUserServiceStringStillWins()
        {
            Assert.That(FriendPermissionsModule.ConnectionStringFrom(Source("Server=friends", "Server=core")), Is.EqualTo("Server=friends"));
        }

        [Test]
        public void NothingSetIsAnEmptyString()
        {
            Assert.That(FriendPermissionsModule.ConnectionStringFrom(new ConfigSource()), Is.EqualTo(string.Empty));
            Assert.That(FriendPermissionsModule.ConnectionStringFrom(Source(null, null)), Is.EqualTo(string.Empty));
        }
    }
}
