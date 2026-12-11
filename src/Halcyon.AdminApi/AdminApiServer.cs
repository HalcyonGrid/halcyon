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
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Halcyon.SharedStore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// The admin API's listener (ADR 0019, 0031): Kestrel on its own address, optionally HTTPS, serving <c>/v1</c> and
    /// the route groups the hosting process passes in. Built as Aperture and the inventory service build theirs: a slim
    /// <see cref="WebApplication"/>, log4net instead of the framework's logging.
    ///
    /// Every answer is JSON. A status without a body gets the <see cref="ApiError"/> shape; an exception gets a 500 with a
    /// fixed message, and its text goes only to the log. Nothing here logs a header, a query string or a body.
    /// </summary>
    public sealed class AdminApiServer : IAsyncDisposable, IDisposable
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The largest request body any route takes.</summary>
        public const long MaxRequestBodyBytes = 1024 * 1024;

        /// <summary>The API's version, the first segment of every route, and the name of its OpenAPI document.</summary>
        public const string Version = "v1";

        /// <summary>Where the OpenAPI document is served.</summary>
        public const string OpenApiPath = "/" + Version + "/openapi.json";

        /// <summary>The name of the OpenAPI security scheme every token route names.</summary>
        public const string BearerScheme = "bearer";

        private readonly WebApplication m_app;
        private readonly ListenEndpoint m_endpoint;
        private readonly X509Certificate2 m_certificate;
        private readonly ITokenStore m_tokenStore;
        private readonly bool m_ownsTokenStore;
        private readonly IIdempotencyStore m_idempotency;
        private readonly JobStore m_jobs;
        private readonly IDisposable[] m_owned;
        private bool m_started;
        private bool m_disposed;

        /// <summary>
        /// How long stopping waits for the answers in flight: a shutdown that stops the process (<c>POST /v1/process/shutdown</c>) gets its
        /// answer, and the event streams end, before the listener closes.
        /// </summary>
        public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

        /// <param name="settings">The <c>[AdminApi]</c> section; its <see cref="AdminApiSettings.Problems"/> must be empty.</param>
        /// <param name="groups">The route groups this process serves.</param>
        /// <param name="isUp">
        /// Whether the process is up; null is always up. A check that throws is down. <c>GET /v1/health</c> reports up only
        /// while this is true and the token store can be reached.
        /// </param>
        /// <param name="tokenStore">
        /// The token store, owned by the caller. Null: the server opens the one <c>[AdminApi] token_store</c> names
        /// (<see cref="OpenTokenStore"/>) and disposes it with itself. Routes get it from the services (<see cref="ITokenStore"/>).
        /// </param>
        /// <param name="sharedStore">
        /// The process's shared store connection, opened by the host with <see cref="RespTokenStore.RequiredFeatures"/> and disposed
        /// by it (ADR 0034: one connection per process). Null: when the token store needs the shared store, the server opens one
        /// from <paramref name="settings"/> and disposes it with itself. Not used when <paramref name="tokenStore"/> is given.
        /// </param>
        /// <exception cref="ConfigException">
        /// The settings have a problem, the TLS certificate cannot be loaded, or the shared store cannot be reached.
        /// </exception>
        public AdminApiServer(AdminApiSettings settings, IEnumerable<AdminApiRouteGroup> groups, Func<bool> isUp = null, ITokenStore tokenStore = null, SharedStoreConnection sharedStore = null, IIdempotencyStore idempotencyStore = null)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            string[] problems = settings.Problems().ToArray();
            if (problems.Length > 0)
                throw new ConfigException("The admin API cannot start: " + String.Join(" ", problems));

            List<AdminApiRouteGroup> groupList = (groups ?? Enumerable.Empty<AdminApiRouteGroup>()).ToList();

            string duplicate = groupList.GroupBy(g => g.Name).Where(g => g.Count() > 1).Select(g => g.Key).FirstOrDefault();
            if (duplicate != null)
                throw new ArgumentException("The route group \"" + duplicate + "\" is given twice.", nameof(groups));

            RouteGroups = groupList.Select(g => g.Name).ToArray();
            m_owned = groupList.Select(g => g.Owned).Where(o => o != null).ToArray();
            m_endpoint = settings.Endpoint;

            m_ownsTokenStore = tokenStore == null;
            m_tokenStore = tokenStore ?? OpenTokenStore(settings, sharedStore);

            // Idempotency records live where the tokens do: the shared store with the RESP token store, this process's memory with the memory one.
            SharedStoreConnection shared = (m_tokenStore as RespTokenStore)?.Connection;
            m_idempotency = idempotencyStore ?? (shared != null ? new RespIdempotencyStore(shared) : new MemoryIdempotencyStore());
            m_jobs = new JobStore(ProcessRun.Id, TimeProvider.System, TimeSpan.FromMinutes(settings.JobRetentionMinutes));
            try
            {
                m_certificate = settings.TlsEnabled ? LoadCertificate(settings) : null;
                m_app = Build(settings, groupList, isUp);
            }
            catch
            {
                if (m_ownsTokenStore)
                    m_tokenStore.Dispose();
                m_certificate?.Dispose();
                DisposeOwned();
                throw;
            }

            if (!settings.TlsEnabled && !m_endpoint.IsLoopback)
            {
                m_log.WarnFormat("[ADMIN API]: Listening on {0} without TLS: passwords and tokens cross the network in the clear "
                    + "unless a proxy in front terminates TLS. Set [AdminApi] tls_certificate, or keep the listener on loopback.", m_endpoint);
            }
        }

        private WebApplication Build(AdminApiSettings settings, List<AdminApiRouteGroup> groupList, Func<bool> isUp)
        {
            X509Certificate2 certificate = m_certificate;

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
            });

            // The API logs through log4net, and only what it chooses to: the framework's logging could write headers.
            builder.Logging.ClearProviders();

            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
                ListenOn(kestrel, m_endpoint, certificate);
            });

            builder.Services.ConfigureHttpJsonOptions(json =>
            {
                // A request with a field the route does not know is refused rather than half-read.
                json.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            });

            // The framework's own generator describes every route from its typed results and declared errors (RouteMetadata).
            builder.Services.AddOpenApi(Version, openApi =>
            {
                openApi.AddDocumentTransformer((document, context, cancel) =>
                {
                    document.Info = new OpenApiInfo
                    {
                        Title = "Halcyon admin API",
                        Version = Version,
                        Description = "Administration of a Halcyon process (ADR 0019). Every error answers { \"error\": \"code\", \"message\": \"...\" }.",
                    };

                    // Every route that needs a token says which scope (ADR 0037 decision 12): the bearer scheme, and per operation the one scope it checks.
                    document.Components ??= new OpenApiComponents();
                    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                    document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "An opaque admin API token (POST /v1/auth/login or POST /v1/tokens)." };
                    return Task.CompletedTask;
                });

                openApi.AddOperationTransformer((operation, context, cancel) =>
                {
                    AccessRule rule = context.Description.ActionDescriptor.EndpointMetadata.OfType<AccessRule>().FirstOrDefault();
                    if (rule != null && !rule.Anonymous)
                    {
                        operation.Security ??= new List<OpenApiSecurityRequirement>();
                        operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerScheme, context.Document)] = rule.AnyOf.ToList() });
                    }
                    return Task.CompletedTask;
                });
            });

            IReadOnlyList<string> origins = settings.NormalizedOrigins;
            if (origins.Count > 0)
            {
                builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
                    .WithOrigins(origins.ToArray())
                    .WithMethods(HttpMethods.Get, HttpMethods.Post, HttpMethods.Delete)
                    .WithHeaders("Authorization", "Content-Type", "Last-Event-ID")));
            }

            builder.Services.AddSingleton<ITokenStore>(m_tokenStore);
            builder.Services.AddSingleton(settings);
            builder.Services.AddSingleton(new AdminOperations(settings, m_tokenStore, m_idempotency, m_jobs));
            BearerHandler.Register(builder.Services);

            WebApplication app = builder.Build();
            RefusalAudit refusals = new RefusalAudit();

            app.Use(async (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    // Answers may carry a token once (login, service tokens): no cache, proxy or browser may keep one.
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers.XContentTypeOptions = "nosniff";
                    return Task.CompletedTask;
                });

                try
                {
                    // Before anything else: a token in the URL is refused, and revoked if it is one (brief 10 stage 3 item 5).
                    if (await QueryTokenGuard.RefuseAsync(context, m_tokenStore))
                        return;
                    await next();
                    refusals.Record(context);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // The caller hung up.
                }
                catch (Microsoft.AspNetCore.Http.BadHttpRequestException e)
                {
                    // A body that is not JSON, too large, or of the wrong type: the framework's own refusal, with its status.
                    if (!context.Response.HasStarted)
                        await WriteError(context, e.StatusCode);
                }
                catch (Halcyon.Framework.Communications.AccountLookupFailedException)
                {
                    // An account could not be looked up (the database did not answer): the service is not available, which is not "no such account" (404) and not an error of the API's own (handoff brief 123 item L3).
                    m_log.WarnFormat("[ADMIN API]: An account lookup was not answered on {0} {1}.", context.Request.Method, context.Request.Path);
                    if (!context.Response.HasStarted)
                        await WriteError(context, StatusCodes.Status503ServiceUnavailable);
                }
                catch (Exception e)
                {
                    // The path only: never the query string, a header or the body, which may hold a credential.
                    m_log.ErrorFormat("[ADMIN API]: Unhandled error on {0} {1}: {2}", context.Request.Method, context.Request.Path, e);
                    if (!context.Response.HasStarted)
                        await WriteError(context, StatusCodes.Status500InternalServerError);
                }
            });

            app.UseStatusCodePages(context => WriteError(context.HttpContext, context.HttpContext.Response.StatusCode));
            app.UseRouting();
            if (origins.Count > 0)
                app.UseCors();
            app.UseAuthentication();
            app.UseAuthorization();

            // Fail closed: the API reports down while its token store cannot be reached (ADR 0019 point 5).
            ITokenStore store = m_tokenStore;
            app.MapOpenApi("/{documentName}/openapi.json");
            CoreEndpoints.Map(app, RouteGroups, () => (isUp == null || isUp()) && store.IsAvailable);

            // Every route of a group needs a valid token at least, and must say what more (or less) it needs: checked here, so a
            // route that says nothing never starts (deny by default).
            foreach (AdminApiRouteGroup group in groupList)
            {
                RouteGroupBuilder routes = app.MapGroup("/" + Version + "/" + group.Name);
                routes.RequireAuthorization(AccessRules.AnyTokenPolicy);
                group.Map(routes);
            }
            CheckAccessRules(app, groupList);

            return app;
        }

        /// <exception cref="InvalidOperationException">A route of a group declares no <see cref="AccessRule"/>.</exception>
        private static void CheckAccessRules(IEndpointRouteBuilder app, IEnumerable<AdminApiRouteGroup> groups)
        {
            string[] prefixes = groups.Select(g => "/" + Version + "/" + g.Name).ToArray();
            foreach (Endpoint endpoint in app.DataSources.SelectMany(source => source.Endpoints))
            {
                string pattern = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? String.Empty;
                if (!prefixes.Any(prefix => pattern == prefix || pattern.StartsWith(prefix + "/", StringComparison.Ordinal)))
                    continue;
                if (endpoint.Metadata.GetMetadata<AccessRule>() == null)
                {
                    throw new InvalidOperationException("The admin API route " + pattern + " declares no access rule: give it RequireScope, "
                        + "RequireToken or AllowWithoutToken.");
                }
            }
        }

        /// <summary>The token store the API uses; routes get the same one from the services as <see cref="ITokenStore"/>.</summary>
        public ITokenStore TokenStore
        {
            get { return m_tokenStore; }
        }

        /// <summary>
        /// The token store <c>[AdminApi] token_store</c> names: <c>memory</c> in this process; <c>resp</c> on the shared store, which
        /// must be configured; <c>auto</c> (the default) the shared store when the process has one (a connection given, or
        /// <c>[SharedStore]</c> set) and this process's memory when it has none.
        /// </summary>
        /// <param name="sharedStore">The process's connection, opened by the host; null opens one from the settings, and the store owns it.</param>
        /// <exception cref="ConfigException">The shared store cannot be reached or refuses a command it needs. The message never holds the connection's password.</exception>
        public static ITokenStore OpenTokenStore(AdminApiSettings settings, SharedStoreConnection sharedStore = null)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            TokenStoreKind kind = settings.TokenStoreKind ?? TokenStoreKind.Auto;
            bool shared = kind == TokenStoreKind.Resp
                || (kind == TokenStoreKind.Auto && (sharedStore != null || settings.SharedStore.IsConfigured));
            if (shared)
            {
                if (sharedStore != null)
                {
                    m_log.InfoFormat("[ADMIN API]: Token store: the shared store at {0}.", sharedStore.Server);
                    return new RespTokenStore(sharedStore);
                }

                SharedStoreConnection own = SharedStoreConnection.Open(settings.SharedStore, RespTokenStore.RequiredFeatures, "halcyon-admin-api");
                m_log.InfoFormat("[ADMIN API]: Token store: the shared store at {0}.", own.Server);
                return new RespTokenStore(own, true);
            }

            m_log.Info(kind == TokenStoreKind.Memory
                ? "[ADMIN API]: Token store: in this process ([AdminApi] token_store = \"memory\"). Tokens vanish when it stops and no other process sees them."
                : "[ADMIN API]: Token store: in this process (no [SharedStore] is configured). Tokens vanish when it stops and no other process sees them; "
                + "a grid with several processes hosting the API needs [SharedStore] connection.");
            return new MemoryTokenStore();
        }

        /// <summary>
        /// Every route of the route groups this server serves (not the health and capabilities routes, and not the OpenAPI document): what the
        /// authorisation tests of every group enumerate, so a route added later cannot be left out of them.
        /// </summary>
        public IReadOnlyList<RouteEndpoint> RouteEndpoints
        {
            get
            {
                string[] prefixes = RouteGroups.Select(g => "/" + Version + "/" + g).ToArray();
                return ((IEndpointRouteBuilder)m_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                    .Where(e => prefixes.Any(prefix => e.RoutePattern.RawText == prefix || (e.RoutePattern.RawText ?? String.Empty).StartsWith(prefix + "/", StringComparison.Ordinal)))
                    .ToList();
            }
        }

        /// <summary>The route groups this process serves, in the order given.</summary>
        public IReadOnlyList<string> RouteGroups { get; }

        /// <summary>The base addresses the server listens on, once started.</summary>
        public IReadOnlyCollection<string> Addresses
        {
            get { return m_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToList() ?? new List<string>(); }
        }

        /// <summary>
        /// The server for a process's configuration, or null when <c>[AdminApi] enabled</c> is false (the default). Logs each
        /// problem and throws when the API is enabled but cannot start.
        /// </summary>
        /// <exception cref="ConfigException">Enabled, and the settings have a problem.</exception>
        public static AdminApiServer FromConfig(IConfigSource source, IEnumerable<AdminApiRouteGroup> groups, Func<bool> isUp = null, SharedStoreConnection sharedStore = null)
        {
            // What the groups hold (a log feed, say) is let go of when no server takes them.
            List<AdminApiRouteGroup> groupList = (groups ?? Enumerable.Empty<AdminApiRouteGroup>()).ToList();
            try
            {
                AdminApiSettings settings = AdminApiSettings.FromConfig(source);

                // A removed setting is not an error: one warning, and it does nothing (ADR 0036).
                if (settings.RemovedAdminMinGodLevel != null)
                {
                    m_log.Warn("[ADMIN API]: [AdminApi] admin_min_god_level is removed and ignored: access to the API follows the scopes an account was granted "
                        + "(docs/admin-api.md, ADR 0036), and god level plays no part. The upgrade granted every account of god level 250 or more its scopes; give an "
                        + "account of a lower band access with hc-database --access-apply observer --user \"First Last\".");
                }

                if (!settings.Enabled)
                {
                    m_log.Info("[ADMIN API]: Off ([AdminApi] enabled is false).");
                    DisposeOwned(groupList);
                    return null;
                }

                string[] problems = settings.Problems().ToArray();
                if (problems.Length > 0)
                {
                    foreach (string problem in problems)
                        m_log.Fatal("[ADMIN API]: " + problem);
                    throw new ConfigException("The admin API is enabled but cannot start: " + String.Join(" ", problems));
                }

                return new AdminApiServer(settings, groupList, isUp, sharedStore: sharedStore);
            }
            catch
            {
                DisposeOwned(groupList);
                throw;
            }
        }

        private static void DisposeOwned(IEnumerable<AdminApiRouteGroup> groups)
        {
            foreach (AdminApiRouteGroup group in groups)
                group.Owned?.Dispose();
        }

        private static X509Certificate2 LoadCertificate(AdminApiSettings settings)
        {
            string certificatePath = AdminApiSettings.ResolvePath(settings.TlsCertificate);
            string keyPath = String.IsNullOrWhiteSpace(settings.TlsKey) ? null : AdminApiSettings.ResolvePath(settings.TlsKey);

            X509Certificate2 pem;
            try
            {
                pem = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
            }
            catch (Exception e) when (e is CryptographicException || e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                // The exception's type only: its message could quote the file.
                throw new ConfigException("[AdminApi] tls_certificate " + certificatePath + (keyPath == null ? "" : " with tls_key " + keyPath)
                    + " is not a PEM certificate with an unencrypted private key (" + e.GetType().Name + ").");
            }

            using (pem)
            {
                if (!pem.HasPrivateKey)
                    throw new ConfigException("[AdminApi] tls_certificate " + certificatePath + " has no private key; name the key file in tls_key.");

                // Windows' TLS cannot use the ephemeral key a PEM file gives; a PKCS#12 round trip makes one it can, on every platform.
                return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
            }
        }

        private static void ListenOn(KestrelServerOptions kestrel, ListenEndpoint endpoint, X509Certificate2 certificate)
        {
            Action<ListenOptions> configure = listen =>
            {
                if (certificate != null)
                    listen.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = certificate });
            };

            if (endpoint.IsAnyHost)
            {
                kestrel.ListenAnyIP(endpoint.Port, configure);
                return;
            }

            IPAddress address;
            if (String.Equals(endpoint.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                address = IPAddress.Loopback;
            }
            else if (!IPAddress.TryParse(endpoint.Host, out address))
            {
                address = Dns.GetHostAddresses(endpoint.Host).FirstOrDefault()
                    ?? throw new ConfigException("[AdminApi] listen: cannot resolve the host \"" + endpoint.Host + "\".");
            }

            kestrel.Listen(address, endpoint.Port, configure);
        }

        private static Task WriteError(HttpContext context, int status)
        {
            context.Response.StatusCode = status;
            return context.Response.WriteAsJsonAsync(ApiError.ForStatus(status));
        }

        /// <exception cref="ConfigException">The address cannot be listened on (in use, or not this machine's).</exception>
        public void Start()
        {
            if (m_disposed)
                return;

            try
            {
                m_app.StartAsync().GetAwaiter().GetResult();
                m_started = true;
            }
            catch (IOException e)
            {
                throw new ConfigException("The admin API cannot listen on " + m_endpoint + " (" + e.Message + "). Every process that hosts "
                    + "the API needs its own [AdminApi] listen address (HALCYON__ADMINAPI__LISTEN).", e);
            }

            m_log.InfoFormat("[ADMIN API]: Listening on {0}; route groups: {1}.", String.Join(", ", Addresses),
                RouteGroups.Count == 0 ? "none" : String.Join(", ", RouteGroups));
        }

        public void Stop()
        {
            if (!m_disposed)
                StopAsync().GetAwaiter().GetResult();
        }

        /// <summary>Stops listening: the requests in flight are told the process is stopping and get <see cref="StopTimeout"/> to answer.</summary>
        private async Task StopAsync()
        {
            if (!m_started)
                return;
            m_started = false;
            using (System.Threading.CancellationTokenSource timeout = new System.Threading.CancellationTokenSource(StopTimeout))
                await m_app.StopAsync(timeout.Token);
        }

        public async ValueTask DisposeAsync()
        {
            if (m_disposed)
                return;

            m_disposed = true;
            try
            {
                await StopAsync();
            }
            catch (Exception e) when (e is OperationCanceledException || e is ObjectDisposedException)
            {
                // Stopping took longer than allowed; disposing closes what is left.
            }
            await m_app.DisposeAsync();
            m_jobs.Dispose();
            m_idempotency.Dispose();
            m_certificate?.Dispose();
            if (m_ownsTokenStore)
                m_tokenStore.Dispose();
            DisposeOwned();
        }

        private void DisposeOwned()
        {
            foreach (IDisposable owned in m_owned ?? Array.Empty<IDisposable>())
                owned.Dispose();
        }

        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
