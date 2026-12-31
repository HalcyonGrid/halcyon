// ApertureServer.cs
//
// Author:
//       Ricky Curtice <ricky@rwcproductions.com>
//
// Copyright (c) 2017 Richard Curtice
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.


using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Halcyon.Framework.Health;

namespace Halcyon.Aperture {
	/// <summary>Aperture's HTTP server: Kestrel hosting <see cref="ApertureEndpoints"/>.</summary>
	public sealed class ApertureServer : IAsyncDisposable, IDisposable {
		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

		private readonly WebApplication _app;
		private readonly HealthFlag _listening;
		private bool _disposed;

		/// <summary>What /health/live, /health/startup and /health/ready report. Startup is complete once the server is listening.</summary>
		public HealthState Health { get; } = new HealthState();

		/// <param name="address">An IP address or host name to listen on, or "*" for every address.</param>
		/// <param name="port">The port to listen on; 0 picks a free one (see <see cref="Addresses"/>).</param>
		public ApertureServer(ApertureOptions options, ChattelReader chattelReader, string address, uint port) {
			options = options ?? throw new ArgumentNullException(nameof(options));
						if (options.NegativeCacheItemLifetime < TimeSpan.Zero) {
				throw new ArgumentOutOfRangeException(nameof(options), "NegativeCacheItemLifetime cannot be negative.");
			}
			if (options.MaxSendBytesPerSecond < 0) {
				throw new ArgumentOutOfRangeException(nameof(options), "MaxSendBytesPerSecond cannot be negative; 0 is no limit.");
			}
			if (string.IsNullOrEmpty(options.AdminToken)) {
				throw new ArgumentException("AdminToken must be set: anyone who knows it can change what Aperture serves.", nameof(options));
			}

			var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions {
				ContentRootPath = AppContext.BaseDirectory,
			});

			builder.Logging.ClearProviders(); // Aperture logs through log4net.

			builder.WebHost.ConfigureKestrel(kestrel => {
				kestrel.AddServerHeader = false;
				kestrel.Limits.MaxRequestBodySize = 0; // Nothing here takes a body.
				ListenOn(kestrel, address, port);
			});

			builder.Services.AddSingleton(options);
			builder.Services.AddSingleton(new CapAdministration(options, chattelReader));

			_listening = Health.AddFlag("listening with its configuration loaded", HealthCheckKind.Startup);

			_app = builder.Build();

			_app.Use(async (context, next) => {
				if (!context.Request.Path.StartsWithSegments("/health")) {
					context.Response.OnStarting(() => {
						context.Response.Headers.AcceptRanges = "bytes";
						return Task.CompletedTask;
					});
				}

				try {
					await next();
				}
				catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) {
					// The viewer hung up.
				}
				catch (Exception e) {
					LOG.Error($"Unhandled error from '{context.Connection.RemoteIpAddress}' on '{context.Request.Path}': {e.Message}", e);

					if (!context.Response.HasStarted) {
						context.Response.Clear();
						context.Response.StatusCode = StatusCodes.Status500InternalServerError;
						context.Response.ContentType = "application/json";
						await context.Response.WriteAsync("{\"error\": \"Server error.  This error has been sent to the developers.\"}");
					}
				}
			});

			HealthEndpoints.Map(_app, Health);
			ApertureEndpoints.Map(_app);
		}

		private static void ListenOn(KestrelServerOptions kestrel, string address, uint port) {
			if (string.IsNullOrWhiteSpace(address) || address == "*") {
				kestrel.ListenAnyIP((int)port);
				return;
			}

			if (!IPAddress.TryParse(address, out var ip)) {
				ip = Dns.GetHostAddresses(address).FirstOrDefault()
					?? throw new ArgumentException($"Cannot resolve the listen address '{address}'.", nameof(address));
			}

			kestrel.Listen(ip, (int)port);
		}

		/// <summary>The base addresses the server is listening on, once started.</summary>
		public IReadOnlyCollection<string> Addresses =>
			_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToList() ?? new List<string>();

		public void Start() {
			if (!_disposed) {
				_app.StartAsync().GetAwaiter().GetResult();
				_listening.Set();
			}
		}

		public void Stop() {
			if (!_disposed) {
				_app.StopAsync().GetAwaiter().GetResult();
			}
		}

		public async ValueTask DisposeAsync() {
			if (!_disposed) {
				_disposed = true;
				await _app.DisposeAsync();
			}
		}

		public void Dispose() {
			DisposeAsync().AsTask().GetAwaiter().GetResult();
		}
	}
}
