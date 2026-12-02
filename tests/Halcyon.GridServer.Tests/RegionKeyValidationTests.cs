using System;
using System.IO;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Grid.Framework;
using Halcyon.Grid.GridServer.Modules;
using LibreMetaverse;
using LoginException = Halcyon.Grid.GridServer.Modules.LoginException;
using NUnit.Framework;

namespace Halcyon.GridServer.Tests
{
    /// <summary>
    /// The keys a region registers with (handoff brief 64 review): a new region must carry the grid's sim pair (its send key is the grid's receive key and the other way round), an existing region must
    /// carry the pair it registered with, and neither a refusal's message nor its log line quotes a key (the message used to list the received and the expected keys, and the grid server logs it).
    /// </summary>
    [TestFixture]
    public class RegionKeyValidationTests
    {
        private const string GridSend = "grid-sim-send-key-0123456789";
        private const string GridRecv = "grid-sim-recv-key-9876543210";

        private sealed class Module : GridXmlRpcModule
        {
            public void Configure(GridConfig config) { m_config = config; }
            public void New(RegionProfileData sim) { ValidateNewRegionKeys(sim); }
            public void Overwrite(RegionProfileData sim, RegionProfileData existing) { ValidateOverwriteKeys(sim, existing); }
        }

        private string m_directory;
        private Module m_module;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-keys-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            string file = Path.Combine(m_directory, "GridServer_Config.xml");
            File.WriteAllText(file, "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"k\" asset_recv_key=\"k\" default_user_server=\"http://127.0.0.1:8002/\" "
                + "user_send_key=\"k\" user_recv_key=\"k\" sim_send_key=\"" + GridSend + "\" sim_recv_key=\"" + GridRecv + "\" database_connect=\"unused\" http_port=\"8001\" "
                + "allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>");
            m_module = new Module();
            m_module.Configure(new GridConfig("GRID SERVER", file));
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_directory, true);
        }

        private static RegionProfileData Region(string send, string recv)
        {
            RegionProfileData region = RegionProfileData.Create(UUID.Random(), "Test", 1000, 1000, "10.0.0.1", 9001, 9000, 8895, 13, ProductRulesUse.FullUse, null, null);
            region.regionSendKey = send;
            region.regionRecvKey = recv;
            return region;
        }

        [Test]
        public void ANewRegionWithTheGridsPairRegisters()
        {
            Assert.DoesNotThrow(() => m_module.New(Region(GridRecv, GridSend)));
        }

        [TestCase("wrong-send", GridSend)]
        [TestCase(GridRecv, "wrong-recv")]
        [TestCase(GridSend, GridRecv)]
        [TestCase(null, GridSend)]
        [TestCase(GridRecv, null)]
        [TestCase("", "")]
        public void ANewRegionWithAnyOtherPairIsRefusedAndNoKeyIsQuoted(string send, string recv)
        {
            LoginException e = Assert.Throws<LoginException>(() => m_module.New(Region(send, recv)));

            AssertNoKey(e, send, recv);
        }

        [Test]
        public void AnExistingRegionMustCarryTheKeysItRegisteredWith()
        {
            RegionProfileData existing = Region("stored-send-key-0123456789", "stored-recv-key-0123456789");

            Assert.DoesNotThrow(() => m_module.Overwrite(Region("stored-send-key-0123456789", "stored-recv-key-0123456789"), existing));
            Assert.Throws<LoginException>(() => m_module.Overwrite(Region("stored-send-key-0123456780", "stored-recv-key-0123456789"), existing));
            Assert.Throws<LoginException>(() => m_module.Overwrite(Region("stored-send-key-0123456789", "stored-recv-key-0123456780"), existing));
            Assert.Throws<LoginException>(() => m_module.Overwrite(Region(null, null), existing));
        }

        [Test]
        public void AnOverwriteRefusalQuotesNoKey()
        {
            RegionProfileData existing = Region("stored-send-key-0123456789", "stored-recv-key-0123456789");

            LoginException e = Assert.Throws<LoginException>(() => m_module.Overwrite(Region("attacker-send-key-xyz", "attacker-recv-key-xyz"), existing));

            AssertNoKey(e, "attacker-send-key-xyz", "attacker-recv-key-xyz", "stored-send-key-0123456789", "stored-recv-key-0123456789");
        }

        private static void AssertNoKey(LoginException e, params string[] keys)
        {
            // What the log gets (the grid server logs the message and an inner exception), and what the region is told.
            string logged = e.Message + (e.InnerException == null ? String.Empty : e.InnerException.Message);
            foreach (string key in new[] { GridSend, GridRecv }.Concat(keys))
            {
                if (!String.IsNullOrEmpty(key))
                    Assert.That(logged, Does.Not.Contain(key));
            }
        }
    }
}
