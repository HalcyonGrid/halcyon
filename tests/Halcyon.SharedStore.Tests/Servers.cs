using System;
using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>The two servers ADR 0019 recommends, in containers started by Testcontainers (ADR 0015).</summary>
    internal static class Servers
    {
        public const string Valkey = "valkey/valkey:9.1";
        public const string Garnet = "ghcr.io/microsoft/garnet:2.2.12";

        /// <summary>Short timeouts so a server that is gone is noticed within the test.</summary>
        public const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        /// <summary>A server on a random host port (<c>args</c> are its own command line); the caller starts and disposes it.</summary>
        public static IContainer Build(string image, params string[] args)
        {
            ContainerBuilder builder = new ContainerBuilder(image)
                .WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp");
            if (args.Length > 0)
                builder = builder.WithCommand(args);
            return builder.Build();
        }

        /// <summary>A server on a given host port, so that it can be stopped and started again at the same address.</summary>
        public static IContainer BuildOnPort(string image, int hostPort, params string[] args)
        {
            ContainerBuilder builder = new ContainerBuilder(image)
                .WithPortBinding(hostPort, 6379)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp");
            if (args.Length > 0)
                builder = builder.WithCommand(args);
            return builder.Build();
        }

        public static string ConnectionOf(IContainer server)
        {
            return server.Hostname + ":" + server.GetMappedPublicPort(6379);
        }

        /// <summary>A loopback port nothing listens on.</summary>
        public static int ClosedPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
