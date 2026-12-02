using System;
using System.Linq;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>DisplayNameStore.FindByDisplayNamePrefix</c> against the real MySQL (brief 20 session C review): the characters of a pattern, <c>%</c> and <c>_</c>, and the two that escape them, the escape
    /// character <c>|</c> and the backslash, are characters of the prefix and nothing else. The capability cleans the text before it gets here, so this is the store's own guard.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class DisplayNameStoreSearchTests
    {
        private DisplayNameStore m_store;
        private readonly string m_tag = Guid.NewGuid().ToString("N").Substring(0, 8);
        private readonly UUID[] m_agents = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };

        private static void Exec(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        [SetUp]
        public void SetUp()
        {
            m_store = new DisplayNameStore(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            string[] names = { "pipe|" + m_tag, "slash\\" + m_tag, "pct%" + m_tag, "und_" + m_tag, "plain " + m_tag };
            for (int i = 0; i < names.Length; i++)
                Exec("INSERT INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (@a, @n, UNIX_TIMESTAMP(), 0)", ("@a", m_agents[i].ToString()), ("@n", names[i]));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (UUID agent in m_agents)
                Exec("DELETE FROM display_names WHERE agent_id = @a", ("@a", agent.ToString()));
        }

        private UUID[] Find(string prefix) { return m_store.FindByDisplayNamePrefix(prefix, 100).Where(m_agents.Contains).ToArray(); }

        [Test]
        public void ThePipeTheEscapeCharacterIsAPlainCharacterOfThePrefix()
        {
            Assert.That(Find("pipe|"), Is.EqualTo(new[] { m_agents[0] }));
            Assert.That(Find("pipe|" + m_tag.Substring(0, 3)), Is.EqualTo(new[] { m_agents[0] }));
            Assert.That(Find("pipe||"), Is.Empty, "two pipes are two characters, not an escaped one");
        }

        [Test]
        public void ABackslashIsAPlainCharacterOfThePrefixAndEscapesNothing()
        {
            Assert.That(Find("slash\\"), Is.EqualTo(new[] { m_agents[1] }));
            Assert.That(Find("slash\\" + m_tag.Substring(0, 3)), Is.EqualTo(new[] { m_agents[1] }));
            Assert.That(Find("slash\\%"), Is.Empty, "a backslash does not turn the percent sign into a literal or the other way round: the prefix is 'slash', a backslash and a percent sign");
        }

        [Test]
        public void APercentSignAndAnUnderscoreAreCharactersNotPatterns()
        {
            Assert.That(Find("pct%"), Is.EqualTo(new[] { m_agents[2] }));
            Assert.That(Find("und_"), Is.EqualTo(new[] { m_agents[3] }));
            Assert.That(Find("p%"), Is.Empty, "not 'p, anything'");
            Assert.That(Find("%" + m_tag), Is.Empty);
            Assert.That(Find("un_"), Is.Empty, "not 'un, one character'");
            Assert.That(Find("pla_n"), Is.Empty);
        }
    }
}
