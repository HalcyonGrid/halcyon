using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework.Names;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The look-alike policy of group names (handoff brief 62, part B item 4) in the groups provider against the real MySQL: a group's name is unique by skeleton among the groups (not among accounts or
    /// regions), a reserved pattern stops a family of names, the claim is released when the group could not be made, the setting chooses off, warn or refuse, and a refusal says nothing of which rule it was.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class GroupNamePolicyProviderTests
    {
        private readonly List<string> m_groups = new List<string>();
        private MySQLNameStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLNameStore(HalcyonDatabase.CoreConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string id in m_groups)
            {
                Sql("DELETE FROM osgroupmembership WHERE GroupID = '" + id + "'");
                Sql("DELETE FROM osgrouprolemembership WHERE GroupID = '" + id + "'");
                Sql("DELETE FROM osrole WHERE GroupID = '" + id + "'");
                Sql("DELETE FROM osgroup WHERE GroupID = '" + id + "'");
                Sql("DELETE FROM name_skeletons WHERE owner_id = '" + id + "'");
            }
        }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private NativeGroupDataProvider Provider(ConfusablesMode mode = ConfusablesMode.Refuse)
        {
            NativeGroupDataProvider provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            provider.Names = new NameGuard(m_store, new NamePolicySettings { Mode = mode });
            return provider;
        }

        private UUID Create(NativeGroupDataProvider provider, string name)
        {
            UUID founder = UUID.Random();
            UUID group = provider.CreateGroup(new GroupRequestID { AgentID = founder, SessionID = UUID.Random() }, name, "charter", true, UUID.Zero, 0, true, false, false, founder);
            if (group != UUID.Zero)
                m_groups.Add(group.ToString());
            return group;
        }

        private static string Letters()
        {
            return new string(Guid.NewGuid().ToByteArray().Take(8).Select(b => (char)('a' + b % 26)).ToArray());
        }

        [Test]
        public void AGroupWhoseNameLooksLikeAnotherGroupsIsRefusedAndTheRefusalIsTaken()
        {
            NativeGroupDataProvider provider = Provider();
            string suffix = Letters();
            Assert.That(Create(provider, "Plrates " + suffix), Is.Not.EqualTo(UUID.Zero));

            foreach (string lookalike in new[] { "P1rates " + suffix, "PLRATES " + suffix, "Рlrates " + suffix })
            {
                Assert.That(Create(provider, lookalike), Is.EqualTo(UUID.Zero), lookalike);
                Assert.That(provider.TakeNameRefusal(), Is.True, "the module tells the viewer one neutral thing");
                Assert.That(provider.TakeNameRefusal(), Is.False, "and is told once");
            }
        }

        [Test]
        public void AGroupMayLookLikeAnAccountOrARegionBecauseEachSetIsOnItsOwn()
        {
            NativeGroupDataProvider provider = Provider();
            string suffix = Letters();
            m_store.TryClaim(NameSet.Account, new[] { "club" + suffix }, Guid.NewGuid().ToString("D"));

            Assert.That(Create(provider, "Club " + suffix.ToUpperInvariant()), Is.Not.EqualTo(UUID.Zero), "an account holds that skeleton, a group may too");
            Sql("DELETE FROM name_skeletons WHERE skeleton_hash = '" + MySQLNameStore.HashOf("club" + suffix) + "' AND name_set = 1");
        }

        [Test]
        public void AReservedPatternStopsAGroupNamedLikeTheGrid()
        {
            NativeGroupDataProvider provider = Provider();

            Assert.That(Create(provider, "Halcyon Helpers " + Letters()), Is.EqualTo(UUID.Zero));
            Assert.That(provider.TakeNameRefusal(), Is.True);
            Assert.That(Create(provider, "HALCYØN Help " + Letters()), Is.EqualTo(UUID.Zero));
            Assert.That(Create(provider, "Moderator"), Is.EqualTo(UUID.Zero), "an exact pattern");
            Assert.That(Create(provider, "Moderators " + Letters()), Is.Not.EqualTo(UUID.Zero), "and not a longer name");
        }

        [Test]
        public void WarnCreatesTheGroupAndOffChecksNothing()
        {
            string suffix = Letters();
            Assert.That(Create(Provider(), "Warned " + suffix), Is.Not.EqualTo(UUID.Zero));

            NativeGroupDataProvider warn = Provider(ConfusablesMode.Warn);
            Assert.That(Create(warn, "Halcyon Warned " + suffix), Is.Not.EqualTo(UUID.Zero), "warn lets a reserved name through");
            Assert.That(warn.TakeNameRefusal(), Is.False);

            NativeGroupDataProvider off = Provider(ConfusablesMode.Off);
            Assert.That(Create(off, "Halcyon Off " + suffix), Is.Not.EqualTo(UUID.Zero), "off checks nothing");
        }

        [Test]
        public void ARefusedNameIsNotRecordedSoTheNameIsFreeForAnotherSpelling()
        {
            NativeGroupDataProvider provider = Provider();
            string suffix = Letters();

            Assert.That(Create(provider, "Admin"), Is.EqualTo(UUID.Zero));

            Assert.That(m_store.OwnersOf(NameSet.Group, ConfusableSkeleton.Keys("Admin")), Is.Empty);
        }

        [Test]
        public void ADatabaseWithoutTheNameTablesCreatesNoGroupAndSaysItCouldNotCheck()
        {
            NativeGroupDataProvider provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            provider.Names = new NameGuard(new MySQLNameStore(HalcyonDatabase.ServerConnectionString + "Database=" + HalcyonDatabase.RegionDatabase + ";"), new NamePolicySettings());

            UUID group = Create(provider, "Unchecked " + Letters());

            Assert.That(group, Is.EqualTo(UUID.Zero), "the region database has no name tables: no group is made rather than one the policy could not check");
            Assert.That(provider.TakeNameRefusal(), Is.False, "and it is not told as a refused name");
            Assert.That(provider.TakeConnectionFailure(), Is.True, "but as the unavailable service it is");
        }
    }
}
