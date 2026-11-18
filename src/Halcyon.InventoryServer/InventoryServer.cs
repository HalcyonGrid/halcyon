/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Health;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The inventory service's HTTP side: two Kestrel servers in one process (ADR inventory/0002 point 1). The viewer
    /// server answers only capability URLs (<see cref="ViewerEndpoints"/>); the internal server answers the control routes
    /// the regions call (<see cref="ControlEndpoints"/>) and the health endpoints, so the shared token never travels on the
    /// side viewers reach.
    /// </summary>
    public sealed class InventoryServer : IAsyncDisposable, IDisposable
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly WebApplication m_viewer;
        private readonly WebApplication m_internal;
        private readonly HealthFlag m_listening;
        private readonly Timer m_sweep;
        private bool m_disposed;

        /// <summary>What /health/live, /health/startup and /health/ready report. Startup is complete once both servers listen.</summary>
        public HealthState Health { get; } = new HealthState();

        /// <summary>The registrations as this copy sees them: the store behind them, with this copy's cache (ADR 0034).</summary>
        public CapabilityRegistry Registry { get; }

        /// <param name="storage">The inventory storage, checked: every read and write is as the capability's agent.</param>
        /// <param name="library">The library inventory, or null for none.</param>
        /// <param name="clock">The clock the memory store's leases and the registry's cache run on; null: the system's.</param>
        /// <param name="wornItems">The item IDs an agent's stored attachment list names (<see cref="WornAttachments"/>), or null for none.</param>
        /// <param name="isGroupMember">
        /// Whether an agent is in a group (<see cref="GroupMembership"/>), for an item's group in AISv3: asked only when an update sets a group,
        /// never cached, and a lookup that throws refuses that update with 503. Null: a change to another group is not made.
        /// </param>
        /// <param name="notecardRecords">The record of the items embedded in notecards, in the inventory database; see <see cref="AisService"/>. Null: none.</param>
        /// <param name="registrations">
        /// Where the registrations are kept (ADR 0034): the grid's shared store, so any copy takes any call; null: this process's
        /// memory, for a single copy with no store. The caller owns it.
        /// </param>
        public InventoryServer(InventoryServerSettings settings, ICheckedInventoryStorage storage, InventoryFolderImpl library, TimeProvider clock = null,
            Func<LibreMetaverse.UUID, ICollection<LibreMetaverse.UUID>> wornItems = null, IRegistrationStore registrations = null,
            Func<LibreMetaverse.UUID, LibreMetaverse.UUID, bool> isGroupMember = null, Halcyon.Data.MySQL.MySQLNotecardRecords notecardRecords = null)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrEmpty(settings.Token))
                throw new ArgumentException("The token must be set: anyone who knows it can register a capability for any agent.", nameof(settings));

            Registry = new CapabilityRegistry(registrations ?? new MemoryRegistrationStore(clock), settings.Lease, settings.RegistrationCache, clock);
            FetchCapabilities fetch = new FetchCapabilities(storage, library);
            AisService ais = new AisService(storage, library, wornItems, settings.AisMaxObjects, isGroupMember, notecardRecords);

            m_viewer = Build(settings.ListenAddress, settings.ViewerPort);
            ViewerEndpoints.Map(m_viewer, Registry, fetch, ais);

            m_internal = Build(settings.ListenAddress, settings.InternalPort);
            HealthEndpoints.Map(m_internal, Health);
            ControlEndpoints.Map(m_internal, Registry, settings.Token);

            m_listening = Health.AddFlag("listening with its configuration loaded", HealthCheckKind.Startup);

            // Expired registrations are refused when they are used; this forgets them (the memory store's, and each copy's cache).
            m_sweep = new Timer(_ => Registry.Sweep(), null, Timeout.Infinite, Timeout.Infinite);
        }

        private static WebApplication Build(string address, int port)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
            });

            // The service logs through log4net, and never logs a control path (it carries the token).
            builder.Logging.ClearProviders();

            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxRequestBodySize = 8 * 1024 * 1024;
                ListenOn(kestrel, address, port);
            });

            WebApplication app = builder.Build();

            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // The caller hung up.
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[INVENTORY SERVER]: Unhandled error from {0} on {1}: {2}", context.Connection.RemoteIpAddress, context.Request.Method, e);
                    if (!context.Response.HasStarted)
                    {
                        context.Response.Clear();
                        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    }
                }
            });

            return app;
        }

        private static void ListenOn(KestrelServerOptions kestrel, string address, int port)
        {
            if (String.IsNullOrWhiteSpace(address) || address == "*")
            {
                kestrel.ListenAnyIP(port);
                return;
            }

            IPAddress ip;
            if (!IPAddress.TryParse(address, out ip))
            {
                ip = Dns.GetHostAddresses(address).FirstOrDefault()
                    ?? throw new ArgumentException("Cannot resolve the listen address '" + address + "'.", nameof(address));
            }

            kestrel.Listen(ip, port);
        }

        private static IReadOnlyCollection<string> AddressesOf(WebApplication app)
        {
            return app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToList() ?? new List<string>();
        }

        /// <summary>The viewer server's base addresses, once started.</summary>
        public IReadOnlyCollection<string> ViewerAddresses { get { return AddressesOf(m_viewer); } }

        /// <summary>The internal server's base addresses, once started.</summary>
        public IReadOnlyCollection<string> InternalAddresses { get { return AddressesOf(m_internal); } }

        public void Start()
        {
            if (m_disposed)
                return;

            m_internal.StartAsync().GetAwaiter().GetResult();
            m_viewer.StartAsync().GetAwaiter().GetResult();
            m_sweep.Change(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
            m_listening.Set();
        }

        public void Stop()
        {
            if (m_disposed)
                return;

            m_sweep.Change(Timeout.Infinite, Timeout.Infinite);
            m_viewer.StopAsync().GetAwaiter().GetResult();
            m_internal.StopAsync().GetAwaiter().GetResult();
        }

        public async ValueTask DisposeAsync()
        {
            if (m_disposed)
                return;

            m_disposed = true;
            m_sweep.Dispose();
            await m_viewer.DisposeAsync();
            await m_internal.DisposeAsync();
        }

        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
