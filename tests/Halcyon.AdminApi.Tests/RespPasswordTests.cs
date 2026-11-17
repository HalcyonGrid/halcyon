using System;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The Compose grid's Valkey asks for a password (review of brief 10 stage 4, F6): the token store works with the password in
    /// its connection string, as <c>HALCYON__ADMINAPI__RESP_CONNECTION</c> carries it there, and a connection without it is
    /// refused. Needs Docker (category Integration); a random port, a container of its own.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class RespPasswordTests
    {
        private const string Password = "throwaway-test-password";
        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private IContainer m_server;
        private string m_address;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = new ContainerBuilder(RespTokenStoreTests.Valkey)
                .WithCommand("valkey-server", "--requirepass", Password, "--protected-mode", "yes", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "resp")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_server.StartAsync(timeout.Token);
            m_address = RespTokenStoreTests.ConnectionOf(m_server);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        [Test]
        public async Task TheStoreWorksWithThePasswordInItsConnectionString()
        {
            using RespTokenStore store = RespTokenStore.Connect(m_address + ",password=" + Password + Timeouts);

            IssuedToken issued = await store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Service,
                UserId = Guid.NewGuid(),
                UserName = "grid manager",
                Scopes = new[] { "console:execute" },
                Label = "grid manager",
                Origin = "test",
            });

            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True);
        }

        [Test]
        public void AConnectionWithoutThePasswordOrWithAWrongOneIsRefusedAndTheMessageNamesNeither()
        {
            foreach (string connection in new[] { m_address + Timeouts, m_address + ",password=not-the-password" + Timeouts })
            {
                Exception e = Assert.Catch(() => RespTokenStore.Connect(connection));
                Assert.That(e.ToString(), Does.Not.Contain(Password));
                Assert.That(e.ToString(), Does.Not.Contain("not-the-password"));
            }
        }
    }
}
