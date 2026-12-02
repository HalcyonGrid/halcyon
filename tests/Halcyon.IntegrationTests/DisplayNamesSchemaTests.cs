using System;
using Halcyon.Configuration;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A grid whose core database has not had upgrade 16 has no display names (the header of <c>0016-display-names.sql</c> says so): the region checks for the table when it loads, logs once and does not
    /// offer the capabilities, instead of answering 500 to every lookup. Against the real MySQL the integration tests share.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class DisplayNamesSchemaTests
    {
        private string m_oldDatabase;
        private Scene m_scene;
        private BaseHttpServer m_server;

        [SetUp]
        public void SetUp()
        {
            m_oldDatabase = "halcyon_nodn_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Sql("CREATE DATABASE `" + m_oldDatabase + "` CHARACTER SET utf8mb4");
            m_scene = SceneHelper.CreateFullScene(9366, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            Sql("DROP DATABASE IF EXISTS `" + m_oldDatabase + "`");
        }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private string OldConnection { get { return HalcyonDatabase.ServerConnectionString + "Database=" + m_oldDatabase + ";"; } }

        private bool Offers(string connection)
        {
            DisplayNamesModule module = new DisplayNamesModule();
            module.Initialize(TomlConfigSource.Parse("[Startup]\ncore_connection_string = \"" + connection.Replace("\\", "\\\\") + "\"\n", "test"));
            module.AddRegion(m_scene);
            module.RegionLoaded(m_scene);
            try
            {
                Caps caps = new Caps(m_server, "dncaps" + Guid.NewGuid().ToString("N"), UUID.Random(), "localhost");
                m_scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);
                bool offered = caps.CapsHandlers.ContainsCap("GetDisplayNames") || caps.CapsHandlers.ContainsCap("SetDisplayName");
                caps.DeregisterHandlers();
                return offered;
            }
            finally
            {
                module.RemoveRegion(m_scene);
            }
        }

        [Test]
        public void TheStoreSaysWhetherTheTableIsThere()
        {
            Assert.That(new DisplayNameStore(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString)).TableExists(), Is.True, "the core schema has had every upgrade");
            Assert.That(new DisplayNameStore(new ConnectionFactory("MySQL", OldConnection)).TableExists(), Is.False, "an empty database has no table");
        }

        [Test]
        public void ARegionOnADatabaseWithoutTheTableDoesNotOfferTheCapabilitiesAndOneWithItDoes()
        {
            Assert.That(Offers(OldConnection), Is.False, "no table, no capabilities: a viewer shows legacy names");
            Assert.That(Offers(HalcyonDatabase.CoreConnectionString), Is.True);
        }
    }
}
