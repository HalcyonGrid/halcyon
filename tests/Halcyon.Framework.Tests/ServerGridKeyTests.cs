using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, item 1, for the three grid servers' XML files: the user server (<c>grid_send_key</c>, <c>grid_recv_key</c>), the grid server (the <c>asset_*</c>, <c>user_*</c> and
    /// <c>sim_*</c> pairs: <c>sim_recv_key</c> is the gate a region registers through) and the messaging server (the <c>user_*</c> and <c>grid_*</c> pairs) each refuse an empty or <c>null</c> key, name
    /// the attribute, and start on <c>allow_insecure_grid_key="true"</c> with one warning.
    /// </summary>
    [TestFixture]
    public class ServerGridKeyTests
    {
        private string _directory;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-server-keys-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_directory, true);
        }

        private string Write(string name, string xml)
        {
            string path = Path.Combine(_directory, name);
            File.WriteAllText(path, xml);
            return path;
        }

        private UserConfig UserServer(string send, string recv, string extra = "")
        {
            return new UserConfig("USER SERVER", Write("UserServer_Config.xml", "<Root>\n  <Config\n"
                + "    default_startup_message=\"Welcome\"\n    default_grid_server=\"http://127.0.0.1:8001/\"\n"
                + "    grid_send_key=\"" + send + "\"\n    grid_recv_key=\"" + recv + "\"\n" + extra + "    default_authentication_server=\"http://127.0.0.1:8002/\"\n"
                + "    library_name=\"Library\"\n    library_location=\"./inventory/Libraries.xml\"\n    database_connect=\"\"\n    http_port=\"8002\"\n    http_ssl=\"False\"\n"
                + "    default_X=\"1000\"\n    default_Y=\"1000\"\n    map_server_uri=\"\"\n    profile_server_uri=\"\"\n"
                + "    enable_hg_login=\"False\"\n    default_loginLevel=\"0\"\n    currency_symbol=\"hal$\"\n  />\n</Root>\n"));
        }

        private GridConfig GridServer(string assetSend, string assetRecv, string userSend, string userRecv, string simSend, string simRecv, string extra = "")
        {
            return new GridConfig("GRID SERVER", Write("GridServer_Config.xml", "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"" + assetSend + "\" asset_recv_key=\"" + assetRecv
                + "\" default_user_server=\"http://127.0.0.1:8002/\" user_send_key=\"" + userSend + "\" user_recv_key=\"" + userRecv + "\" sim_send_key=\"" + simSend + "\" sim_recv_key=\"" + simRecv + "\" "
                + extra + "database_connect=\"unused\" http_port=\"8001\" allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>"));
        }

        private MessageServerConfig Messaging(string userSend, string userRecv, string gridSend, string gridRecv, string extra = "")
        {
            return new MessageServerConfig("MESSAGING SERVER", Write("MessagingServer_Config.xml", "<Root><Config default_user_server=\"http://127.0.0.1:8002/\" user_send_key=\"" + userSend
                + "\" user_recv_key=\"" + userRecv + "\" default_grid_server=\"http://127.0.0.1:8001/\" grid_send_key=\"" + gridSend + "\" grid_recv_key=\"" + gridRecv + "\" " + extra
                + "database_connect=\"unused\" http_port=\"8006\" http_ssl=\"False\" published_ip=\"127.0.0.1\" /></Root>"));
        }

        // ---- the user server --------------------------------------------------------------------------------------------------------------

        [Test]
        public void TheUserServerWithRealKeysStartsInSilence()
        {
            GridKeyCheck check = UserServer("abcdef0123456789", "fedcba9876543210").CheckGridKeys();

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Null);
        }

        [TestCase("null", "abc123", "grid_send_key")]
        [TestCase("abc123", "null", "grid_recv_key")]
        [TestCase("", "abc123", "grid_send_key")]
        [TestCase("abc123", "", "grid_recv_key")]
        public void TheUserServerRefusesADefaultKeyAndNamesIt(string send, string recv, string named)
        {
            GridKeyCheck check = UserServer(send, recv).CheckGridKeys();

            Assert.That(check.Problem, Is.Not.Null);
            Assert.That(check.Problem, Does.Contain(named).And.Contain("UserServer_Config.xml").And.Contain("openssl rand -hex 32"));
        }

        [Test]
        public void TheUserServerOptInStartsOnNullWithOneWarning()
        {
            GridKeyCheck check = UserServer("null", "null", "    allow_insecure_grid_key=\"true\"\n").CheckGridKeys();

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Does.Contain("allow_insecure_grid_key"));
        }

        [Test]
        public void TheUserServerWithAnUnsetEnvironmentReferenceIsRefused()
        {
            Environment.SetEnvironmentVariable("HALCYON_TEST_UNSET_KEY_64", null);

            GridKeyCheck check = UserServer("$HALCYON_TEST_UNSET_KEY_64", "abc123").CheckGridKeys();

            Assert.That(check.Problem, Does.Contain("grid_send_key").And.Contain("environment variable"));
        }

        [Test]
        public void TheUserServerReadsAKeyFromTheEnvironmentLikeTheComposeFileDoes()
        {
            Environment.SetEnvironmentVariable("HALCYON_TEST_SET_KEY_64", "a-real-key-from-the-environment");
            try
            {
                GridKeyCheck check = UserServer("$HALCYON_TEST_SET_KEY_64", "$HALCYON_TEST_SET_KEY_64").CheckGridKeys();

                Assert.That(check.Problem, Is.Null);
            }
            finally
            {
                Environment.SetEnvironmentVariable("HALCYON_TEST_SET_KEY_64", null);
            }
        }

        // ---- the grid server --------------------------------------------------------------------------------------------------------------

        [Test]
        public void TheGridServerWithRealKeysStartsInSilence()
        {
            Assert.That(GridServer("a", "b", "c", "d", "e", "f").CheckGridKeys().Problem, Is.Null);
        }

        [TestCase("null", "b", "c", "d", "e", "f", "asset_send_key")]
        [TestCase("a", "null", "c", "d", "e", "f", "asset_recv_key")]
        [TestCase("a", "b", "null", "d", "e", "f", "user_send_key")]
        [TestCase("a", "b", "c", "null", "e", "f", "user_recv_key")]
        [TestCase("a", "b", "c", "d", "null", "f", "sim_send_key")]
        [TestCase("a", "b", "c", "d", "e", "null", "sim_recv_key")]
        [TestCase("a", "b", "c", "d", "e", "", "sim_recv_key")]
        public void TheGridServerChecksEachOfItsSixKeysSeparately(string assetSend, string assetRecv, string userSend, string userRecv, string simSend, string simRecv, string named)
        {
            GridKeyCheck check = GridServer(assetSend, assetRecv, userSend, userRecv, simSend, simRecv).CheckGridKeys();

            Assert.That(check.Problem, Does.Contain(named));
            Assert.That(check.Problem, Does.Contain("GridServer_Config.xml"));
        }

        [Test]
        public void TheGridServerOptInStartsOnNullWithOneWarning()
        {
            GridKeyCheck check = GridServer("null", "null", "null", "null", "null", "null", "allow_insecure_grid_key=\"true\" ").CheckGridKeys();

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Not.Null);
        }

        // ---- the messaging server ---------------------------------------------------------------------------------------------------------

        [Test]
        public void TheMessagingServerWithRealKeysStartsInSilence()
        {
            Assert.That(Messaging("a", "b", "c", "d").CheckGridKeys().Problem, Is.Null);
        }

        [TestCase("null", "b", "c", "d", "user_send_key")]
        [TestCase("a", "null", "c", "d", "user_recv_key")]
        [TestCase("a", "b", "null", "d", "grid_send_key")]
        [TestCase("a", "b", "c", "null", "grid_recv_key")]
        public void TheMessagingServerChecksEachOfItsFourKeysSeparately(string userSend, string userRecv, string gridSend, string gridRecv, string named)
        {
            GridKeyCheck check = Messaging(userSend, userRecv, gridSend, gridRecv).CheckGridKeys();

            Assert.That(check.Problem, Does.Contain(named));
            Assert.That(check.Problem, Does.Contain("MessagingServer_Config.xml"));
        }

        [Test]
        public void TheMessagingServerOptInStartsOnNullWithOneWarning()
        {
            GridKeyCheck check = Messaging("null", "null", "null", "null", "allow_insecure_grid_key=\"true\" ").CheckGridKeys();

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Not.Null);
        }

        [Test]
        public void NoServerMessageQuotesAKey()
        {
            GridKeyCheck check = Messaging("S3cretUserSend", "null", "null", "S3cretGridRecv").CheckGridKeys();

            Assert.That(check.Problem, Does.Not.Contain("S3cretUserSend").And.Not.Contain("S3cretGridRecv"));
        }
    }
}
