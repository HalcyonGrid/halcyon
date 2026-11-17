using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using OpenSim.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// A service's HTTP side, built by <see cref="ServiceAppBuilder"/>: Kestrel on the configured address and port, the health endpoints,
    /// and the admin API's listener when the service hosts one. <see cref="Start"/> opens the listeners; <see cref="Stop"/> closes them.
    /// The order of a shutdown is <see cref="ServiceProgram"/>'s: readiness to 503, the drain, then <see cref="Stop"/>.
    /// </summary>
    public sealed class ServiceApp : IAsyncDisposable, IDisposable
    {
        private readonly WebApplication m_app;
        private readonly HealthFlag m_listening;
        private bool m_disposed;

        internal ServiceApp(WebApplication app, HealthState health, HealthFlag listening, AdminApiServer adminApi, IReadOnlyList<TokenExemptRoute> tokenExemptions)
        {
            TokenExemptions = tokenExemptions;
            m_app = app;
            Health = health;
            m_listening = listening;
            AdminApiServer = adminApi;
        }

        /// <summary>What the health endpoints report. <see cref="Start"/> completes start-up; <c>Health.BeginShutdown()</c> turns readiness to 503.</summary>
        public HealthState Health { get; }

        /// <summary>The routes the service declared as exempt from the token (<see cref="ServiceAppBuilder.ExemptFromToken"/>): empty for a service that declared none, which is the default.</summary>
        public IReadOnlyList<TokenExemptRoute> TokenExemptions { get; }

        /// <summary>The admin API listener the service hosts, or null when it hosts none or <c>[AdminApi] enabled</c> is not set in the environment.</summary>
        public AdminApiServer AdminApiServer { get; }

        /// <summary>The base addresses the service listens on, once started (with the real port when the port was 0).</summary>
        public IReadOnlyCollection<string> Addresses
        {
            get { return m_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToList() ?? new List<string>(); }
        }

        /// <summary>The services of the container, for a test that wants to read what the service registered.</summary>
        public IServiceProvider Services { get { return m_app.Services; } }

        /// <exception cref="System.IO.IOException">The address is in use (or any other failure of Kestrel to listen).</exception>
        /// <exception cref="HostedServiceStartException">A hosted service the service added threw when it started.</exception>
        /// <exception cref="CannotListenException">The admin API cannot listen where it was told to.</exception>
        public void Start()
        {
            Start(CancellationToken.None);
        }

        /// <param name="cancellationToken">Cancelled when the process is told to stop while it is still starting: the hosted services' <c>StartAsync</c> get it.</param>
        /// <exception cref="OperationCanceledException">The start was cancelled.</exception>
        public void Start(CancellationToken cancellationToken)
        {
            if (m_disposed)
                return;

            m_app.StartAsync(cancellationToken).GetAwaiter().GetResult();
            try
            {
                AdminApiServer?.Start();
            }
            catch (Halcyon.Configuration.ConfigException e)
            {
                // The admin API's own sentences name the listener, never a secret.
                throw new CannotListenException(e.Message);
            }
            m_listening.Set();
        }

        public void Stop()
        {
            if (m_disposed)
                return;

            AdminApiServer?.Stop();
            m_app.StopAsync().GetAwaiter().GetResult();
        }

        public async ValueTask DisposeAsync()
        {
            if (m_disposed)
                return;

            m_disposed = true;
            if (AdminApiServer != null)
                await AdminApiServer.DisposeAsync();
            await m_app.DisposeAsync();
        }

        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
