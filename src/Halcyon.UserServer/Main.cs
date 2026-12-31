/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Net;
using System.Reflection;
using System.Timers;

using log4net;
using log4net.Config;
using Halcyon.Configuration;
using LibreMetaverse;

using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Console;
using Halcyon.Framework.Health;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;
using Halcyon.Grid.UserServer.Modules;
using System.Threading;

namespace Halcyon.Grid.UserServer
{
    /// <summary>
    /// Grid user server main class
    /// </summary>
    public class OpenUser_Main : BaseHalcyonServer, IGridServiceCore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected UserConfig Cfg;

        protected UserDataBaseService m_userDataBaseService;

        public Modules.UserManager m_userManager;

        protected UserServerAvatarAppearanceModule m_avatarAppearanceModule;
        protected UserServerFriendsModule m_friendsModule;

        public UserLoginService m_loginService;
        public MessageServersConnector m_messagesService;

        protected GridInfoServiceModule m_gridInfoService;

        /// <summary>Halcyon.toml with the environment over it, as read at start-up; <c>get_grid_info</c> is answered from it (<c>[GridInfo]</c>, <c>[GridPages] public_url</c>).</summary>
        private IConfigSource m_configuration;

        protected UserServerCommandModule m_consoleCommandModule;
        protected UserServerEventDispatchModule m_eventDispatcher;

        protected Halcyon.AdminApi.AdminApiServer m_adminApi;
        private IConfig m_securityConfig;

        /// <summary>[UserServer] startup_console_commands_file: a file of console commands to run at start-up.</summary>
        private string m_startupCommandsFile;

        /// <summary>[UserServer] profile_cache_seconds: how long a profile may be served without reading storage again (0 to 60, default 0).</summary>
        private int m_profileCacheSeconds;

        /// <summary>
        /// The process's one connection to the grid's shared store (ADR 0034), from the environment as the admin API reads it ([SharedStore]
        /// connection), or null when the grid has none (one copy of everything). The registry of messaging servers and the admin API's token store
        /// both stand on it; it is disposed last.
        /// </summary>
        private Halcyon.SharedStore.SharedStoreConnection m_sharedStore;

        /// <summary>[UserServer] message_server_lease_seconds: how long a messaging server's registration lives without renewal (default 180).</summary>
        private int m_messageServerLeaseSeconds;

        /// <summary>[UserServer] login_settings_cache_seconds: how long a copy keeps the login level and message of the day it read (0 to 60, default 5).</summary>
        private int m_loginSettingsCacheSeconds;

        /// <summary>[SignUp] modes (ADR 0051 decision 2): the sign-up modes in force while no row <c>signup_modes</c> exists. Read at start-up; a bad word stops the start.</summary>
        private SignUpSettings m_signUpSettings;

        /// <summary>[Terms] as configured, and the version and the record built from it (ADR 0051 decision 8): the terms are asked at login and at sign-up only where [Terms] require says so.</summary>
        private TermsSettings m_termsSettings;
        private Halcyon.Data.MySQL.TermsVersionSetting m_termsVersion;
        private Halcyon.Framework.Communications.Services.AccountTerms m_terms;

        /// <summary>[TwoFactor] (ADR 0051 decision 12): off unless <c>enabled</c>, and then the key it needs is read at start-up (no key, no start). The service exists only while it is on.</summary>
        private TwoFactorSettings m_twoFactorSettings;
        private Halcyon.Framework.Communications.Services.AccountTwoFactor m_twoFactor;
        private Halcyon.Framework.Communications.Services.CredentialCheck m_credentialCheck;
        private Halcyon.Framework.Communications.Services.TwoFactorSwitchWatch m_twoFactorWatch;

        /// <summary>[PasswordReset] (ADR 0051 decision 9): off unless <c>channels</c> names one. The store and the operator's code exist always (the admin routes answer "off" without a channel); the redeem service exists only while a channel is in force.</summary>
        private PasswordResetSettings m_passwordResetSettings;
        private Halcyon.Data.MySQL.PasswordResetStore m_passwordResetStore;
        private Halcyon.Framework.Communications.Services.PasswordResetCodes m_passwordResetCodes;
        private PasswordResetIssuer m_passwordResetIssuer;
        private PasswordResetService m_passwordReset;

        /// <summary>[WebSession] (ADR 0051 decision 10): the sign-in token and the browser session. Off unless set; the service exists only while it is on.</summary>
        private WebSessionSettings m_webSessionSettings;
        private WebSessionService m_webSession;
        private WebSignInService m_webSignIn;
        private Halcyon.Security.IThrottleCounters m_throttleCounters;

        /// <summary>[AccountService]: the secret of the account service channel the grid pages call (ADR 0051 decision 1.3). No token, no routes.</summary>
        private AccountServiceSettings m_accountServiceSettings;

        /// <summary>The sign-up modes in force, shared by every copy of the user server (the row <c>signup_modes</c> of gridsettings, or <c>[SignUp] modes</c> while there is none).</summary>
        private Halcyon.Data.MySQL.SignUpModesSetting m_signUpModes;
        private SignUpService m_signUp;

        /// <summary>The invitation codes (core upgrade 22) and the hourly sweep of the ended ones (ADR 0051 decisions 5 and 16). The resident's own calls (<see cref="AccountInviteService"/>) are wired with the browser session, in <see cref="RegisterHttpHandlers"/>.</summary>
        private Halcyon.Data.MySQL.SignUpInviteStore m_signUpInvites;
        private InviteSweeper m_inviteSweeper;

        /// <summary>The approval queue (core upgrade 23): the applications and their account service calls (ADR 0051 decision 6).</summary>
        private Halcyon.Data.MySQL.SignUpApplicationStore m_signUpApplications;
        private SignUpApplicationService m_applicationService;

        /// <summary>[UserServer] message_server_cache_seconds: how long a copy keeps the list of messaging servers it read (0 to 60, default 5).</summary>
        private int m_messageServerCacheSeconds;

        public static void Main(string[] args)
        {
            // The executable is its own container health probe; nothing else may run first (ADR 0028).
            if (HealthCheckCommand.IsRequested(args))
            {
                Environment.ExitCode = HealthCheckCommand.Run(args);
                return;
            }

            // Before a request is sent: the runtime would keep memory for each one.
            Halcyon.Framework.Metrics.HttpClientMetrics.TurnOff();

            // Please note that if you are changing something in this function you should check to see if you need to change the other server's Main functions as well.

            // Under any circumstance other than an explicit exit the exit code should be 1.
            Environment.ExitCode = 1;

            // Worker threads must not take the operating system's culture (ADR 0025).
            Halcyon.Framework.Culture.SetDefaultCulture();

            // Limits only the HttpWebRequest calls that remain; the calls between Halcyon processes go through GridKeyRequest.Pooled, which has no connection limit.
            ServicePointManager.DefaultConnectionLimit = 12;

            // Add the arguments supplied when running the application to the configuration
            var configSource = new ArgvConfigSource(args);

            configSource.Alias.AddAlias("On", true);
            configSource.Alias.AddAlias("Off", false);
            configSource.Alias.AddAlias("True", true);
            configSource.Alias.AddAlias("False", false);
            configSource.Alias.AddAlias("Yes", true);
            configSource.Alias.AddAlias("No", false);

            configSource.AddSwitch("Startup", "background");
            configSource.AddSwitch("Startup", "pidfile");

            TerminalAvailability.Background = configSource.Configs["Startup"].GetBoolean("background", false);

            m_log.Info("[SERVER]: Launching UserServer...");

            var pidFile = new PIDFileManager(configSource.Configs["Startup"].GetString("pidfile", string.Empty));
            XmlConfigurator.Configure();

            var userserver = new OpenUser_Main();

            pidFile.SetStatus(PIDFileManager.Status.Starting);
            userserver.Startup();

            pidFile.SetStatus(PIDFileManager.Status.Running);
            userserver.Work(configSource.Configs["Startup"].GetBoolean("background", false));
        }

        public OpenUser_Main()
        {
            m_console = ConsoleFactory.Create("User");
            MainConsole.Instance = m_console;
        }

        public void Work(bool background)
        {
            if (background)
            {
                WaitForProcessExit();
            }
            else
            {
                m_console.Notice("Enter help for a list of commands\n");

                while (true)
                {
                    m_console.Prompt();
                }
            }
        }

        /// <summary>
        /// Records the skeleton keys of the accounts and the groups that hold none, at every start, in the background (<see cref="Halcyon.Framework.Names.NameAudit.ResumeBackfill"/>: bounded pages with a pause between
        /// them, resumed where an earlier run, a toolkit-made account or a grid that ran in <c>warn</c> left names without a key). It logs how many names have no key and how it ended. An existing conflict is not changed,
        /// only reported by <c>halcyon-admin names conflicts</c>. A database that has not had the upgrade is said so once, and the account names are then refused until it is run (or
        /// <c>[NamePolicy] Confusables</c> is <c>off</c>).
        /// </summary>
        private static void BackfillNameSkeletons(Halcyon.Data.MySQL.MySQLNameStore store, Halcyon.Framework.Names.NameGuard guard)
        {
            try
            {
                Halcyon.Framework.Names.NameAudit audit = new Halcyon.Framework.Names.NameAudit(store, guard);
                foreach (Halcyon.Framework.Names.NameSet set in new[] { Halcyon.Framework.Names.NameSet.Account, Halcyon.Framework.Names.NameSet.Group })
                    audit.ResumeBackfill(set);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[NAMES]: The look-alike keys of the existing names could not be recorded ({0}). Run hc-database --upgrade --type core (core upgrade 20), then restart or run halcyon-admin names backfill; until then new account names cannot be checked", e.GetType().Name);
            }
        }

        protected override void StartupSpecific()
        {
            // [Metrics] from the environment only, as [AdminApi]: these servers read no Halcyon.toml.
            StartMetrics(new EnvironmentConfigSource(), "halcyon-userserver");
            // [UserServer] shutdown_drain_seconds (default 0): read from Halcyon.toml and the environment as the other [UserServer] keys are, in StartupCoreComponents.

            StartupCoreComponents();

            //setup services/modules
            StartupUserServerModules();

            StartOtherComponents();

            //PostInitialize the modules
            PostInitializeModules();

            // Console commands to run once the modules have registered them, before the server counts as started:
            // the Compose grids make their test account here (ADR 0028). Not set: nothing runs.
            if (!String.IsNullOrEmpty(m_startupCommandsFile))
                RunCommandScript(m_startupCommandsFile);

            //register http handlers and start http server
            m_log.Info("[STARTUP]: Starting HTTP process");
            RegisterHttpHandlers();
            m_httpServer.Start();

            // The admin API (ADR 0019, 0031), off unless HALCYON__ADMINAPI__ENABLED=true. The grid servers read [AdminApi]
            // from the environment only: where one installation shares Halcyon.toml between a simulator and the grid
            // servers, the simulator's [AdminApi] must not start a second listener on the same address here.
            // It serves auth and the access routes (the accounts are here), tokens (this process's); its token store then backs the
            // permission-change hook and the viewer login's throttle.
            EnvironmentConfigSource adminApiConfig = new EnvironmentConfigSource();
            Halcyon.AdminApi.AdminApiSettings adminApiSettings = Halcyon.AdminApi.AdminApiSettings.FromConfig(adminApiConfig);
            Halcyon.AdminApi.Auth.AdminAccounts accounts = Halcyon.AdminApi.Auth.AdminAccounts.From(m_userDataBaseService,
                Halcyon.AdminApi.Auth.AdminApiHosting.EstateRolesFrom(Cfg.DatabaseConnect),
                Halcyon.AdminApi.Auth.AdminApiHosting.GrantsFrom(Cfg.DatabaseConnect));
            System.Collections.Generic.List<Halcyon.AdminApi.AdminApiRouteGroup> adminApiGroups = new System.Collections.Generic.List<Halcyon.AdminApi.AdminApiRouteGroup>
            {
                Halcyon.AdminApi.Auth.AuthRoutes.Group(new Halcyon.AdminApi.Auth.AdminLogin(accounts, adminApiSettings, m_securityConfig) { TrustedProxies = m_httpServer.TrustedProxies, TwoFactor = m_twoFactor, SwitchOffWatch = m_twoFactorWatch }),
                Halcyon.AdminApi.Auth.TokenRoutes.Group(),
                // The process routes (shutdown, no restart) and the jobs and their event stream: every API-hosting process serves them (ADR 0037).
                Halcyon.AdminApi.Operations.ProcessRoutes.Group(new Halcyon.AdminApi.Operations.ProcessControl
                {
                    Name = Halcyon.AdminApi.Operations.ProcessNames.ForThisHost("userserver", (int)Cfg.HttpPort),
                    Version = VersionInfo.Version,
                    StartedAt = StartedAt,
                    Shutdown = () => Shutdown(),
                }),
                Halcyon.AdminApi.Jobs.JobRoutes.JobsGroup(),
                Halcyon.AdminApi.Jobs.JobRoutes.EventsGroup(),
                // This process's log and its level: the console appender's lines, cleaned.
                Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.Group(Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.FindConsoleAppender()),
                // The grid's login settings and default region and login lists: rows of gridsettings that every copy of this server reads, so these routes set no copy's memory (ADR 0037).
                Halcyon.AdminApi.Grid.GridRoutes.UserServerGroup(Halcyon.AdminApi.Operations.ProcessNames.ForThisHost("userserver", (int)Cfg.HttpPort),
                    new Halcyon.AdminApi.Grid.LoginSettingsControl
                    {
                        Read = () => new Halcyon.AdminApi.Grid.LoginSettingsModel(m_loginService.Settings.Level, m_loginService.Settings.Message),
                        Update = (level, text) => m_loginService.Settings.Update(level, text),
                    },
                    new Halcyon.AdminApi.Grid.LocationListControl { Read = () => m_loginService.DefaultRegions.Current, Set = list => m_loginService.DefaultRegions.Set(list) },
                    new Halcyon.AdminApi.Grid.LocationListControl { Read = () => m_loginService.DefaultLogins.Current, Set = list => m_loginService.DefaultLogins.Set(list) },
                    // The sign-up modes: the row signup_modes, shared by every copy (ADR 0051 decision 2).
                    new Halcyon.AdminApi.Grid.SignUpControl { Read = () => m_signUpModes.Current, Set = modes => m_signUpModes.Set(modes) },
                    // The terms version: the row terms_version, shared by every copy (ADR 0051 decision 8.1). Where the terms are asked is configuration only.
                    new Halcyon.AdminApi.Grid.TermsControl
                    {
                        Read = () => new Halcyon.AdminApi.Grid.TermsModel(m_termsVersion.Current, m_termsSettings.Require),
                        Set = version => m_termsVersion.Set(version),
                    },
                    // The grid's counts (ADR 0052 point 6): read from the core database, kept 60 seconds by this process.
                    new Halcyon.AdminApi.Grid.GridCountsControl { Read = new Halcyon.Data.MySQL.MySQLGridCounts(Cfg.DatabaseConnect).Read }),
            };
            // The access routes (role templates, an account's scopes, who holds a scope) go where the accounts are, and the log-off of an account (this process knows where an account is).
            adminApiGroups.AddRange(Halcyon.AdminApi.Auth.AdminApiHosting.AccessGroups(accounts, Cfg.DatabaseConnect, m_userDataBaseService, (user, message) =>
                m_loginService.LogOffAccount(m_userDataBaseService.ReadUserProfile(new LibreMetaverse.UUID(user), false), message), m_signUpSettings?.ApplicationDays ?? 14,
                ReadAccountTerms, m_webSession == null ? null : (Func<Guid, int>)(user => m_webSession.EndAccountStrict(new LibreMetaverse.UUID(user))), m_twoFactor,
                new Halcyon.AdminApi.Grid.PasswordResetControl
                {
                    Enabled = () => m_passwordResetSettings.Enabled,
                    // Making or cancelling a code also clears the account's count of wrong tries.
                    Issue = (user, held, by) => m_passwordResetIssuer.Issue(user, held, by),
                    Cancel = (user, held) => m_passwordResetIssuer.Cancel(user, held),
                },
                // A website's password check (ADR 0052 point 4): the login's own gate, throttle and second factor (this copy's, read when asked), behind a scope granted one by one.
                credentials: new Halcyon.AdminApi.Auth.CredentialsControl
                {
                    Enabled = () => m_credentialCheck.Enabled,
                    Check = request => m_credentialCheck.Check(request),
                    TrustedProxies = m_httpServer.TrustedProxies,
                },
                // The home of an account (ADR 0052 point 5): the region is the grid server's, asked by id as the login asks for a home region.
                homeRegion: id =>
                {
                    LibreMetaverse.UUID regionId = new LibreMetaverse.UUID(id);
                    Halcyon.Data.RegionProfileData found = m_loginService.FindRegion(regionId);
                    return found == null ? null : new Halcyon.AdminApi.Auth.HomeRegion(found.UUID.Guid, found.regionHandle);
                }));
            m_adminApi = Halcyon.AdminApi.AdminApiServer.FromConfig(adminApiConfig, adminApiGroups, () => !Health.IsShuttingDown, m_sharedStore);
            Halcyon.AdminApi.Auth.AdminApiHosting.Attach(m_adminApi, m_securityConfig, Cfg.DatabaseConnect);
            m_adminApi?.Start();



            base.StartupSpecific();
        }

        protected virtual void StartupCoreComponents()
        {
            Cfg = new UserConfig("USER SERVER", (Path.Combine(Util.configDir(), "UserServer_Config.xml")));

            // The key it sends a region with every login is the grid's root secret: empty or "null" is not a start.
            if (!GridKeySettings.Enforce(m_log, Cfg.CheckGridKeys()))
                Environment.Exit(1);

            m_httpServer = new BaseHttpServer(Cfg.HttpPort, null);
            HealthHttpHandler.Register(m_httpServer, Health);

            RegisterInterface<CommandConsole>(m_console);
            RegisterInterface<UserConfig>(Cfg);

            IConfigSource defaultConfig = ConfigFiles.OpenWithLegacyFallback(Path.Combine(Util.configDir(), "Halcyon.toml"));
            if (defaultConfig == null)
                throw new FileNotFoundException("Halcyon.toml (or the legacy Halcyon.ini) not found in " + Path.GetFullPath(Util.configDir()));

            // HALCYON__SECTION__KEY variables override the file, as they do for the simulator (ADR 0016), so that
            // the connection string need not be in a file.
            defaultConfig.Merge(new EnvironmentConfigSource());
            m_configuration = defaultConfig;

            // Sign-up and the account service channel (ADR 0051): every switch is off unless set, and a bad setting stops the start with a sentence that names the key, never a value.
            m_signUpSettings = SignUpSettings.From(defaultConfig);
            m_termsSettings = TermsSettings.From(defaultConfig);
            m_passwordResetSettings = PasswordResetSettings.From(defaultConfig);
            m_accountServiceSettings = AccountServiceSettings.From(defaultConfig, Environment.GetEnvironmentVariables());
            // Two-factor login (ADR 0051 decision 12): with [TwoFactor] enabled and no key (or one that is not 64 hexadecimal characters) there is no start, and the sentence names the key, never what the file held.
            m_twoFactorSettings = TwoFactorSettings.From(defaultConfig, Environment.GetEnvironmentVariables());
            m_webSessionSettings = WebSessionSettings.From(defaultConfig);
            IConfig startupConfig = defaultConfig.Configs["Startup"];
            IConfig inventoryConfig = defaultConfig.Configs["Inventory"];
            m_startupCommandsFile = defaultConfig.Configs["UserServer"]?.GetString("startup_console_commands_file", String.Empty);

            // On a stop readiness turns 503 and the process keeps serving for this long (default 0: stops at once), so a balancer that polls readiness sends no request to a closed port.
            ConfigureShutdownDrain(defaultConfig, "UserServer");

            // A copy of the user server keeps no session, and by default no profile, so that every copy answers from the database
            // (ADR 0032). An operator whose database cannot take the reads may allow a few seconds; that is then how stale a profile
            // can be on every copy.
            m_profileCacheSeconds = defaultConfig.Configs["UserServer"]?.GetInt("profile_cache_seconds", 0) ?? 0;
            if (m_profileCacheSeconds < 0 || m_profileCacheSeconds > UserDataCaching.MaxUserServerProfileSeconds)
                throw new InvalidOperationException("[UserServer] profile_cache_seconds is " + m_profileCacheSeconds
                    + "; it must be from 0 to " + UserDataCaching.MaxUserServerProfileSeconds + " (0 keeps no profile in memory).");

            // The registry of messaging servers: a lease and the time a copy keeps the list it read. A messaging server registers every
            // 60 seconds, so a lease under 90 seconds would drop a live one between renewals; that is a warning, not an error (tests use short ones).
            m_messageServerLeaseSeconds = defaultConfig.Configs["UserServer"]?.GetInt("message_server_lease_seconds", MessageServerDefaults.LeaseSeconds) ?? MessageServerDefaults.LeaseSeconds;
            if (m_messageServerLeaseSeconds < MessageServerDefaults.MinLeaseSeconds || m_messageServerLeaseSeconds > MessageServerDefaults.MaxLeaseSeconds)
                throw new InvalidOperationException("[UserServer] message_server_lease_seconds is " + m_messageServerLeaseSeconds
                    + "; it must be from " + MessageServerDefaults.MinLeaseSeconds + " to " + MessageServerDefaults.MaxLeaseSeconds + " (default " + MessageServerDefaults.LeaseSeconds + ").");
            if (m_messageServerLeaseSeconds < 90)
                m_log.WarnFormat("[STARTUP]: [UserServer] message_server_lease_seconds is {0}; a messaging server registers every 60 seconds, so a lease under 90 seconds can drop a running one between renewals.", m_messageServerLeaseSeconds);
            m_messageServerCacheSeconds = defaultConfig.Configs["UserServer"]?.GetInt("message_server_cache_seconds", MessageServerDefaults.CacheSeconds) ?? MessageServerDefaults.CacheSeconds;
            if (m_messageServerCacheSeconds < 0 || m_messageServerCacheSeconds > MessageServerDefaults.MaxCacheSeconds)
                throw new InvalidOperationException("[UserServer] message_server_cache_seconds is " + m_messageServerCacheSeconds
                    + "; it must be from 0 to " + MessageServerDefaults.MaxCacheSeconds + " (default " + MessageServerDefaults.CacheSeconds + ").");

            // The login level and message of the day are in MySQL; a copy reads them through a cache, which is the bound on how long another copy's change goes unseen.
            m_loginSettingsCacheSeconds = defaultConfig.Configs["UserServer"]?.GetInt("login_settings_cache_seconds", (int)LoginSettings.DefaultCacheFor.TotalSeconds) ?? (int)LoginSettings.DefaultCacheFor.TotalSeconds;
            if (m_loginSettingsCacheSeconds < 0 || m_loginSettingsCacheSeconds > 60)
                throw new InvalidOperationException("[UserServer] login_settings_cache_seconds is " + m_loginSettingsCacheSeconds
                    + "; it must be from 0 to 60 (default " + (int)LoginSettings.DefaultCacheFor.TotalSeconds + ").");

            // The grid's shared store, when it has one: this process opens one connection, for the registry above and for the admin API's token store. A store
            // that is named and cannot be reached stops the start-up (ADR 0034 point 7); none named means one copy of everything and everything in this process.
            m_sharedStore = Halcyon.SharedStore.SharedStoreConnection.OpenFromConfig(new EnvironmentConfigSource(),
                Halcyon.AdminApi.Tokens.RespTokenStore.RequiredFeatures | RespMessageServerStore.RequiredFeatures | RespHeldAgentStore.RequiredFeatures
                // The browser session's commands are probed only when it is on, so that a grid with it off and a strict ACL starts as it did (nothing changes with every switch off).
                | (m_webSessionSettings.Enabled ? RespWebSessionStore.RequiredFeatures : Halcyon.SharedStore.SharedStoreFeatures.None), "halcyon-userserver");

            // Behind a layer-7 balancer every caller comes from the balancer's address, which the trusted-network checks of 31 handlers would
            // believe. A balancer listed here is believed about who called, in X-Forwarded-For (ForwardedAddress: the rightmost entry that is
            // not itself a listed proxy); no other peer's header is read. Empty (the default) believes no header. An invalid entry stops the start.
            try
            {
                m_httpServer.TrustedProxies = TrustedProxies.Parse(defaultConfig.Configs["UserServer"]?.GetString("trusted_proxies", String.Empty));
            }
            catch (FormatException e)
            {
                throw new InvalidOperationException(e.Message, e);
            }

            if (m_httpServer.TrustedProxies.WideRanges.Count > 0)
                m_log.WarnFormat("[STARTUP]: [UserServer] trusted_proxies lists {0}, a range wider than /8 (IPv4) or /32 (IPv6): probably too wide. List the balancer's exact addresses; "
                    + "a region, the messaging server or the bridge inside a listed range would have its direct calls treated as proxy calls with no header and refused.",
                    string.Join(", ", m_httpServer.TrustedProxies.WideRanges));

            m_log.InfoFormat(m_httpServer.TrustedProxies.Count == 0
                ? "[STARTUP]: Client addresses: X-Forwarded-For is not believed ([UserServer] trusted_proxies is empty); every caller is the TCP peer"
                : "[STARTUP]: Client addresses: X-Forwarded-For is believed from {0} trusted proxy address or range entries ([UserServer] trusted_proxies)",
                m_httpServer.TrustedProxies.Count);

            // How passwords are stored and checked (ADR 0021): the user server is where grid logins are verified.
            Halcyon.Security.PasswordVerifier.Configure(Halcyon.Security.Argon2Settings.From(defaultConfig.Configs["Security"]));

            // Viewer logins are throttled by name and address (throttle_viewer_logins, default on), in this process until the
            // admin API, if enabled, hands over its shared token store (below).
            m_securityConfig = defaultConfig.Configs["Security"];
            Halcyon.Security.LoginThrottle.ConfigureViewer(m_securityConfig, null);
            Halcyon.Security.LoginGate.Configure(m_securityConfig);

            ConfigSettings settings = new ConfigSettings();
            settings.CoreConnectionString = startupConfig.GetString("core_connection_string");

            ObsoleteSettings.Warn(defaultConfig);

            // Everything has defaults
            settings.InventorySource = inventoryConfig.GetString("legacy_inventory_source", settings.CoreConnectionString);
            settings.InventorySource = inventoryConfig.GetString("inventory_connection_string", settings.InventorySource);

            // The schema gate (ADR 0047 point 8): before this process opens a connection of its own or listens, each database it uses is read once. A database older than this build needs, or made by a
            // newer major, stops the start (exit code 1, one Fatal line naming the series, the levels and the hc-database command); a newer schema of this major never does.
            if (!Halcyon.Data.SchemaGate.Passes("USER SERVER", new[]
                {
                    Halcyon.Data.SchemaTarget.Core(Cfg.DatabaseConnect ?? String.Empty),
                    Halcyon.Data.SchemaTarget.Core(settings.InventorySource ?? String.Empty),
                    Halcyon.Data.SchemaTarget.Core(settings.CoreConnectionString ?? String.Empty),
                }))
                Environment.Exit(Halcyon.Data.SchemaGate.ExitCode);

            // Two-factor login switched off over accounts that have a second factor in use (ADR 0051 decision 12): no start, the sentence says how many and the way out. The
            // schema is at the level by now (the gate above), so the table is there.
            try
            {
                TwoFactorSwitch.RefuseStartIfInUse(m_twoFactorSettings.Enabled, new Halcyon.Data.MySQL.AccountTwoFactorStore(Cfg.DatabaseConnect));
            }
            catch (InvalidOperationException e)
            {
                // One Fatal line and the configuration exit code (a restart does not help), as the schema gate does, and not an unhandled exception's dump.
                m_log.Fatal("[STARTUP]: " + e.Message);
                Environment.Exit(1);
            }

            new Halcyon.Data.Inventory.MySQL.MySqlInventoryPlugin().Initialize(settings);
        }

        /// <summary>
        /// Start up the user manager
        /// </summary>
        protected virtual void StartupUserServerModules()
        {
            m_log.Info("[STARTUP]: Establishing data connection");

            CommunicationsManager commsManager = new UserServerCommsManager();

            //setup database access service, for now this has to be created before the other modules.
            m_userDataBaseService = new UserDataBaseService(commsManager, UserDataCaching.UserServer(m_profileCacheSeconds));
            m_log.InfoFormat("[STARTUP]: User data: sessions are read from storage on every check; profile cache {0}",
                m_profileCacheSeconds == 0 ? "off (0 seconds)" : m_profileCacheSeconds + " seconds");
            m_userDataBaseService.Initialize(this);
            RegisterInterface<UserDataBaseService>(m_userDataBaseService);

            // Every account made from here on (the admin API, the console, the start-up script below) is dressed once in the library's default outfit.
            // Set before the script runs. The library is read on first use; a bad setting stops the start.
            string defaultOutfit = Halcyon.Data.DefaultOutfit.ParseSetting(m_configuration.Configs["Library"]);
            if (defaultOutfit == null)
            {
                m_log.Info("[STARTUP]: New accounts are not dressed ([Library] default_outfit is empty): they start with the empty appearance");
            }
            else
            {
                m_userDataBaseService.DefaultOutfit = Halcyon.Data.DefaultOutfit.FromLibraryFiles(Cfg.LibraryXmlfile, Cfg.LibraryName, defaultOutfit);
                m_log.InfoFormat("[STARTUP]: New accounts are dressed with the library folder \"{0}\" ([Library] default_outfit)", defaultOutfit);
            }

            // The look-alike policy of the account names: [NamePolicy] Confusables = off, warn or refuse (the default), the skeletons kept in core upgrade 20's table. Every account made from
            // here on is checked and recorded by UserProfileManager.AddUser; the accounts and groups that have no skeleton recorded get it recorded, in the background, at every start.
            Halcyon.Framework.Names.NamePolicySettings namePolicy = Halcyon.Framework.Names.NamePolicySettings.From(m_configuration);
            Halcyon.Data.MySQL.MySQLNameStore nameStore = new Halcyon.Data.MySQL.MySQLNameStore(Cfg.DatabaseConnect);
            m_userDataBaseService.Names = new Halcyon.Framework.Names.NameGuard(nameStore, namePolicy);
            m_log.InfoFormat("[STARTUP]: Look-alike names: [NamePolicy] Confusables is {0}", namePolicy.Mode.ToString().ToLowerInvariant());
            if (namePolicy.Mode != Halcyon.Framework.Names.ConfusablesMode.Off)
                System.Threading.Tasks.Task.Run(() => BackfillNameSkeletons(nameStore, m_userDataBaseService.Names));

            // Where the migration to Argon2id stands (ADR 0021), for an operator reading the log at debug level.
            if (m_log.IsDebugEnabled)
            {
                Halcyon.Security.PasswordStats stats = m_userDataBaseService.GetPasswordStats();
                if (stats != null)
                    m_log.DebugFormat("[STARTUP]: Passwords: {0}", stats);
            }

            //TODO: change these modules so they fetch the databaseService class in the PostInitialize method
            m_userManager = new Modules.UserManager(m_userDataBaseService);
            m_userManager.Initialize(this);

            m_avatarAppearanceModule = new UserServerAvatarAppearanceModule(m_userDataBaseService);
            m_avatarAppearanceModule.Initialize(this);

            m_friendsModule = new UserServerFriendsModule(m_userDataBaseService);
            m_friendsModule.Initialize(this);

            m_consoleCommandModule = new UserServerCommandModule();
            m_consoleCommandModule.Initialize(this);

            // The messaging servers that registered are in the grid's shared store when it has one, so every copy sends every notice to every one of them
            // within the cache life; with none they are in this process, which is right for one copy only.
            IMessageServerStore messageServers = m_sharedStore != null ? new RespMessageServerStore(m_sharedStore) : new MemoryMessageServerStore();
            m_log.InfoFormat(m_sharedStore != null
                ? "[STARTUP]: Message servers: registered in the shared store at {0} (lease {1} s, list cached {2} s)"
                : "[STARTUP]: Message servers: registered in this process (no [SharedStore] is set; one copy of the user server only; lease {1} s)",
                m_sharedStore?.Server, m_messageServerLeaseSeconds, m_messageServerCacheSeconds);
            m_messagesService = new MessageServersConnector(new MessageServerRegistry(messageServers,
                TimeSpan.FromSeconds(m_messageServerLeaseSeconds), TimeSpan.FromSeconds(m_messageServerCacheSeconds)));
            m_messagesService.Initialize(this);

            m_gridInfoService = new GridInfoServiceModule();
            m_gridInfoService.Initialize(this, m_configuration);
        }

        protected virtual void StartOtherComponents()
        {
            StartupLoginService();
            //
            // Get the minimum defaultLevel to access to the grid
            //
            // The login level and message of the day are rows of gridsettings that every copy reads; default_loginLevel and the start-up message
            // are what there is while no row exists. Nothing is written here: a restart must not reopen a grid an operator closed.
            m_loginService.UseGridSettings(new MySQLGridSettings(Cfg.DatabaseConnect), (int)Cfg.DefaultUserLevel, TimeSpan.FromSeconds(m_loginSettingsCacheSeconds));
            // The default region and login lists are rows of the same table, so every copy of the user server uses one list (ADR 0037); the files are what there is while no row exists.
            m_loginService.UseSharedDefaultLocations(new MySQLGridSettings(Cfg.DatabaseConnect), TimeSpan.FromSeconds(m_loginSettingsCacheSeconds));
            // The sign-up modes are a row of the same table (ADR 0051 decision 2): [SignUp] modes is what there is while no row exists.
            m_signUpModes = new Halcyon.Data.MySQL.SignUpModesSetting(new MySQLGridSettings(Cfg.DatabaseConnect), m_signUpSettings.Modes, TimeSpan.FromSeconds(m_loginSettingsCacheSeconds));
            m_log.InfoFormat("[STARTUP]: Sign-up modes: {0} (from [SignUp] modes while the row signup_modes of gridsettings does not exist; every mode is off unless set)",
                m_signUpSettings.Modes.Count == 0 ? "none (sign-up is closed)" : String.Join(", ", m_signUpSettings.Modes));
            m_gridInfoService.UseSignUpModes(() => m_signUpModes.Current);

            // The terms (ADR 0051 decision 8): the version is a row of the same table, [Terms] version is what there is while no row exists, and with [Terms] require not empty and no version there is no start.
            StartTerms();

            // The throttles of sign-up (ADR 0051 decision 7) are counted in the grid's shared store when it has one, so that every copy of the user server counts together; with none they are counted in this process,
            // which is right for the one copy such a grid runs. The browser session counts its refused exchanges there too.
            Halcyon.Security.IThrottleCounters signUpCounters = m_sharedStore != null
                ? new Halcyon.AdminApi.Auth.TokenStoreThrottleCounters(new Halcyon.AdminApi.Tokens.RespTokenStore(m_sharedStore))
                : new Halcyon.Security.MemoryThrottleCounters();
            m_throttleCounters = signUpCounters;
            StartWebSession(signUpCounters);
            // A password change (the account page's, the operator's, a resident's reset) forgets the account's remembered computers, whatever this copy's switch says: the table is there since core upgrade 25.
            m_userDataBaseService.TwoFactorStore = new Halcyon.Data.MySQL.AccountTwoFactorStore(Cfg.DatabaseConnect);
            if (m_twoFactorSettings.Enabled)
            {
                // The counters of the guess limits are the same shared ones as sign-up's, under their own names; the lock itself is in the database row (core upgrade 25), so every copy of this server sees it.
                m_twoFactor = new Halcyon.Framework.Communications.Services.AccountTwoFactor(new Halcyon.Data.MySQL.AccountTwoFactorStore(Cfg.DatabaseConnect), m_twoFactorSettings.Keys, signUpCounters,
                    m_twoFactorSettings.RememberDays, TimeProvider.System);
                // The viewer login asks for the code after the password and the terms (ADR 0051 decision 13), and refuses the web login key for an account that has a second factor.
                m_loginService.TwoFactor = m_twoFactor;
            }
            else
            {
                // The switch is off here. The start-up check passed (no confirmed row then); another copy with the switch on may confirm one later, and then a password alone must not let that account in through this copy
                // (M1 of the C5 review): the watch counts the confirmed rows at most once a minute and refuses the logins of an account that has one.
                m_twoFactorWatch = new Halcyon.Framework.Communications.Services.TwoFactorSwitchWatch(new Halcyon.Data.MySQL.AccountTwoFactorStore(Cfg.DatabaseConnect));
                m_loginService.SwitchOffWatch = m_twoFactorWatch;
            }
            m_log.InfoFormat("[STARTUP]: Two-factor login: {0}", m_twoFactor == null
                ? "off ([TwoFactor] enabled is not true); logins of an account that another copy has a second factor for are refused, the confirmed rows being counted once a minute"
                : "on; the key is read; a computer is remembered for " + m_twoFactorSettings.RememberDays + " days; wrong codes are limited per address and per account, counted "
                    + (m_sharedStore != null ? "in the shared store at " + m_sharedStore.Server : "in this process (no [SharedStore] is set; one copy of the user server only)"));
            m_signUpInvites = new Halcyon.Data.MySQL.SignUpInviteStore(Cfg.DatabaseConnect);
            m_signUpApplications = new Halcyon.Data.MySQL.SignUpApplicationStore(Cfg.DatabaseConnect);
            m_signUp = new SignUpService(m_userDataBaseService, m_signUpModes, m_signUpSettings, signUpCounters, Halcyon.Security.LoginGate.Shared, m_signUpInvites, m_signUpApplications, m_terms);
            m_applicationService = new SignUpApplicationService(m_userDataBaseService, m_signUpModes, m_signUpSettings, signUpCounters, m_signUpApplications, m_signUpInvites);
            // Password reset by the resident (ADR 0051 decision 9, core upgrade 27): the operator's code. The store is there either way, for the admin routes' answer of "off" and for the sweep of codes left from a time it was on.
            m_passwordResetStore = new Halcyon.Data.MySQL.PasswordResetStore(Cfg.DatabaseConnect);
            m_passwordResetCodes = new Halcyon.Framework.Communications.Services.PasswordResetCodes(m_passwordResetStore, m_passwordResetSettings.CodeHours);
            m_passwordResetIssuer = new PasswordResetIssuer(m_passwordResetCodes, signUpCounters);
            if (m_passwordResetSettings.Enabled)
            {
                // A reset ends the account's viewer session as `user log-off` does; the remembered computers are deleted in the redeem's own transaction, whatever this copy's two-factor switch says (L5).
                m_passwordReset = new PasswordResetService(m_userDataBaseService, m_passwordResetStore, m_passwordResetSettings, signUpCounters, Halcyon.Security.LoginGate.Shared,
                    user => m_loginService.LogOffAccount(m_userDataBaseService.ReadUserProfile(new LibreMetaverse.UUID(user), false), PasswordResetService.LogOffMessage) == Halcyon.AdminApi.Grid.LogoffResult.Done);
            }
            m_log.InfoFormat("[STARTUP]: Password reset: {0}", m_passwordReset == null
                ? "off ([PasswordReset] channels is empty)"
                : "on (" + String.Join(", ", m_passwordResetSettings.Channels) + "); a code lasts " + m_passwordResetSettings.CodeHours + " hours; wrong tries are limited to " + m_passwordResetSettings.AttemptsPerAddressPerHour + " an hour from one address and "
                    + m_passwordResetSettings.AttemptsPerAccountPerHour + " an hour at one account, counted " + (m_sharedStore != null ? "in the shared store at " + m_sharedStore.Server : "in this process (no [SharedStore] is set; one copy of the user server only)"));
            m_inviteSweeper = new InviteSweeper(m_signUpInvites, m_signUpSettings.InviteHistoryDays, m_signUpApplications, m_passwordResetStore);
            m_inviteSweeper.Start();
            m_log.InfoFormat("[STARTUP]: Invitation codes: wrong codes limited to {0} an hour from one address; residents' own codes: {1}; ended codes are swept after {2} days, by every copy of this server",
                m_signUpSettings.WrongCodesPerAddressPerHour,
                m_signUpSettings.ResidentInvites <= 0 ? "none ([SignUp] resident_invites is 0)" : m_webSessionSettings.Enabled ? "up to " + m_signUpSettings.ResidentInvites + " unused at once, made on the account page" : "up to " + m_signUpSettings.ResidentInvites + " unused at once, but the account page needs [WebSession] enabled, so none are served",
                m_signUpSettings.InviteHistoryDays);
            m_log.InfoFormat("[STARTUP]: Applications (approval mode): at most {0} wait at once, {1} from one address a day and {4} an hour on the grid; one waits {2} days and an approved one may be finished for as long; the note is {3}; lapsed ones are swept by every copy of this server",
                m_signUpSettings.ApplicationsPendingMax, m_signUpSettings.ApplicationsPerAddressPerDay, m_signUpSettings.ApplicationDays, m_signUpSettings.AskNote ? "asked for" : "not asked for", m_signUpSettings.ApplicationsPerHour);
            m_log.InfoFormat(m_sharedStore != null
                ? "[STARTUP]: Sign-up throttles: counted in the shared store at {0} ({1} posts an hour and {2} accounts a day from one address, {3} accounts an hour on the grid)"
                : "[STARTUP]: Sign-up throttles: counted in this process (no [SharedStore] is set; one copy of the user server only; {1} posts an hour and {2} accounts a day from one address, {3} accounts an hour on the grid)",
                m_sharedStore?.Server, m_signUpSettings.PostsPerAddressPerHour, m_signUpSettings.AccountsPerAddressPerDay, m_signUpSettings.AccountsPerHour);
            m_log.InfoFormat("[STARTUP]: Account service: {0}", m_accountServiceSettings.Enabled
                ? "POST " + AccountServiceRoutes.Prefix + "* is served (the grid pages' channel; its token is set)"
                : "off ([AccountService] token is not set, so the routes are not there)");
            m_log.InfoFormat("[STARTUP]: Login level and message of the day: from gridsettings, cached {0} s (while there is no row: level {1} and the start-up message)", m_loginSettingsCacheSeconds, Cfg.DefaultUserLevel);

            // The regions that hold something of a session whose viewer is late (ADR 0048 point 5) are in the grid's shared store when it has one, so a login at any copy reaches them all; with none they are in this process.
            m_loginService.HeldAgents = m_sharedStore != null ? (IHeldAgentStore)new RespHeldAgentStore(m_sharedStore) : new MemoryHeldAgentStore();
            m_log.InfoFormat(m_sharedStore != null
                ? "[STARTUP]: Held sessions: listed in the shared store at {0}"
                : "[STARTUP]: Held sessions: listed in this process (no [SharedStore] is set; one copy of the user server only)", m_sharedStore?.Server);

            RegisterInterface<UserLoginService>(m_loginService); //TODO: should be done in the login service

            m_eventDispatcher = new UserServerEventDispatchModule(m_userManager, m_messagesService, m_loginService);
            m_eventDispatcher.Initialize(this);
        }

        /// <summary>
        /// Builds the terms (ADR 0051 decision 8) from [Terms], the row terms_version and the address of the terms page, and gives them to the login. With require not empty and no version in force the construction throws and the
        /// server does not start, with a sentence that names the keys.
        /// </summary>
        private void StartTerms()
        {
            Halcyon.Data.MySQL.AccountTermsStore store = new Halcyon.Data.MySQL.AccountTermsStore(Cfg.DatabaseConnect);
            m_termsVersion = new Halcyon.Data.MySQL.TermsVersionSetting(new MySQLGridSettings(Cfg.DatabaseConnect), m_termsSettings.Version, TimeSpan.FromSeconds(m_loginSettingsCacheSeconds));
            m_terms = new Halcyon.Framework.Communications.Services.AccountTerms(store, m_termsSettings.Require, () => m_termsVersion.Current,
                Halcyon.Framework.Communications.Services.GridPagesUrls.TermsAddress(m_configuration), m_termsSettings.LoginMessage);
            m_loginService.Terms = m_terms;
            m_log.InfoFormat("[STARTUP]: Terms: asked {0} (from [Terms] require); version {1} (from the row terms_version of gridsettings, or [Terms] version while there is no row)",
                m_terms.Require.Count == 0 ? "nowhere" : "at " + String.Join(" and ", m_terms.Require), m_terms.Version == null ? "none set" : "in force");
        }

        /// <summary>
        /// Builds the browser session (ADR 0051 decision 10) when <c>[WebSession] enabled</c> is set: its store (the shared store, or this process's memory when there is none), the conditions for a login to carry a sign-in token,
        /// and the service, which the login asks for the token and the code that ends an agent's session asks to end the browsers. Off, nothing is built and nothing changes.
        /// </summary>
        private void StartWebSession(Halcyon.Security.IThrottleCounters counters)
        {
            if (!m_webSessionSettings.Enabled)
            {
                m_log.Info("[STARTUP]: Browser session: off ([WebSession] enabled is not set)");
                EndBrowserSessionsLeftInTheSharedStore();
                return;
            }

            IWebSessionStore store = m_sharedStore != null ? (IWebSessionStore)new RespWebSessionStore(m_sharedStore) : new MemoryWebSessionStore();
            WebSessionPreconditions conditions = new WebSessionPreconditions(m_webSessionSettings, m_accountServiceSettings.Enabled,
                Halcyon.Framework.Communications.Services.GridPagesUrls.PublicUrl(m_configuration), WebProfileSetting(), new MySqlRegionHostSource(Cfg.DatabaseConnect), TimeProvider.System);
            m_webSession = new WebSessionService(m_webSessionSettings, store, m_userDataBaseService, conditions, TimeProvider.System, counters);
            m_loginService.WebSignIn = m_webSession;
            Halcyon.Security.WebSessionEnding.Current = m_webSession;
            m_log.InfoFormat(m_sharedStore != null
                ? "[STARTUP]: Browser session: on; sign-in tokens live {0} s and sessions {1} h, kept in the shared store at {2}"
                : "[STARTUP]: Browser session: on; sign-in tokens live {0} s and sessions {1} h, kept in this process (no [SharedStore] is set; one copy of the user server only)",
                m_webSessionSettings.SignInTokenSeconds, m_webSessionSettings.MaxHours, m_sharedStore?.Server);

            // The sign-in page makes sessions of its own; with it off, the ones an earlier start made are ended for good (a second generation, raised here).
            m_webSession.LoginThrottleIsOn = () => m_loginService.Throttle != null;
            m_webSession.LoginLevelAllows = m_loginService.LoginLevelAllows;
            if (m_webSessionSettings.SignInPage && m_loginService.Throttle == null)
                m_log.Warn("[STARTUP]: Browser session: the sign-in page is set on ([WebSession] sign_in_page) but stays closed: the viewer login's throttle is off ([Security] throttle_viewer_logins = false), and a password form open to everyone is not offered without a limit on the tries. Turn the throttle on to use the page.");
            else if (m_webSessionSettings.SignInPage)
                m_log.Info("[STARTUP]: Browser session: the sign-in page is on ([WebSession] sign_in_page): a resident may sign in from any browser on the grid pages, and a session so made ends at " + m_webSessionSettings.MaxHours + " h, on sign-out, on a change of the password and as the operator ends it, and not with a viewer's log-off");
            else
                EndPageSessionsLeftInTheSharedStore();

            // The generation is read once now (and kept): a store that cannot be asked is said at start-up, and no session is made or served until a later call can read it.
            m_webSession.LoadGeneration();

            // The conditions are checked once now so that an operator sees what is missing at start-up, not at the first login.
            conditions.Problem();
        }

        /// <summary>
        /// With the browser session off and a shared store, raises the sessions' generation by one (a single <c>INCR</c> of <c>halcyon:websessiongen:0</c>, no scan): every session made before is of an earlier generation,
        /// so a switch turned off and on again does not bring back the sessions that were good before. It says only that it did so, and a store that cannot be reached is one warning that names no key.
        /// </summary>
        private void EndBrowserSessionsLeftInTheSharedStore()
        {
            Halcyon.SharedStore.SharedStoreConnection store = m_sharedStore;
            if (store == null)
                return;

            try
            {
                RespWebSessionStore.BumpGeneration(store);
                m_log.Info("[STARTUP]: Browser session: off, so the generation of the browser sessions in the shared store was raised: no session made before this start is good again if it is switched on.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[STARTUP]: Browser session: off, but the generation of the browser sessions in the shared store could not be raised ({0}); a session made before may be good again if it is switched on within its hours (at most max_hours). Start this copy again once the store can be reached, or switch the session on only after those hours.", e.GetType().Name);
            }
        }

        /// <summary>
        /// With the sign-in page off and a shared store, raises the page-made sessions' generation by one (<c>INCR</c> of <c>halcyon:websessiongen:1</c>), so a page session made before is no session if the page is switched on again. A store that
        /// cannot be reached is one warning that names no key.
        /// </summary>
        private void EndPageSessionsLeftInTheSharedStore()
        {
            Halcyon.SharedStore.SharedStoreConnection store = m_sharedStore;
            if (store == null)
                return;

            try
            {
                RespWebSessionStore.BumpPageGeneration(store);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[STARTUP]: Browser session: the sign-in page is off, but the generation of its sessions in the shared store could not be raised ({0}); a session it made before may be good again if the page is switched on within its hours (at most max_hours).", e.GetType().Name);
            }
        }

        /// <summary>The web profile address the grid sends viewers to, as a setting's name, or null when there is none: a viewer would send the sign-in cookie to it with certificate checking off (ADR 0051 decision 10.8).</summary>
        private string WebProfileSetting()
        {
            if (!String.IsNullOrWhiteSpace(Cfg.ProfileServerURI))
                return "profile_server_uri in UserServer_Config.xml";
            IConfig info = m_configuration?.Configs["GridInfo"];
            if (info != null)
            {
                foreach (string key in info.GetKeys())
                {
                    if ((String.Equals(key, "web_profile_url", StringComparison.OrdinalIgnoreCase) || String.Equals(key, "profileuri", StringComparison.OrdinalIgnoreCase))
                        && !String.IsNullOrWhiteSpace(info.GetString(key, String.Empty)))
                        return "[GridInfo] " + key;
                }
            }
            return null;
        }

        /// <summary>What GET /v1/users/{id}/terms reads: null for an account that is not there.</summary>
        private Halcyon.AdminApi.Grid.UserTermsModel ReadAccountTerms(Guid user)
        {
            // A lookup that could not be made throws (the route answers 503), and only an account that is not there is null.
            if (m_userDataBaseService.ReadUserProfile(new LibreMetaverse.UUID(user), false) == null)
                return null;

            string version = m_terms.Version;
            return new Halcyon.AdminApi.Grid.UserTermsModel(version, version != null && m_terms.HasAccepted(user),
                System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(m_terms.History(user), a => new Halcyon.AdminApi.Grid.TermsAcceptanceModel(a.Version, DateTimeOffset.FromUnixTimeSeconds(a.Accepted), Halcyon.Framework.Communications.Services.TermsRules.ViaWord(a.Via)))));
        }

        /// <summary>
        /// Start up the login service
        /// </summary>
        /// <param name="inventoryService"></param>
        protected virtual void StartupLoginService()
        {
            m_loginService = new UserLoginService(
                m_userDataBaseService, new LibraryRootFolder(Cfg.LibraryXmlfile, Cfg.LibraryName), Cfg.MapServerURI, Cfg.ProfileServerURI, Cfg, Cfg.DefaultStartupMsg, new RegionProfileServiceProxy());
            // A website's password check (ADR 0052 point 4) asks this login service's gate, throttle and second factor, whichever is set by the time it is asked.
            m_credentialCheck = new Halcyon.Framework.Communications.Services.CredentialCheck(m_loginService, m_userDataBaseService);
        }

        protected virtual void PostInitializeModules()
        {
            m_consoleCommandModule.PostInitialize(); //it will register its Console command handlers in here
            m_userDataBaseService.PostInitialize();
            m_messagesService.PostInitialize();
            m_eventDispatcher.PostInitialize(); //it will register event handlers in here
            m_gridInfoService.PostInitialize();
            m_userManager.PostInitialize();
            m_avatarAppearanceModule.PostInitialize();
            m_friendsModule.PostInitialize();
        }

        protected virtual void RegisterHttpHandlers()
        {
            m_loginService.RegisterHandlers(m_httpServer);

            // The resident's own calls (ADR 0051 decision 11): each takes the resident from the browser session's value and asks the password again, through the login's gate and throttle. With no browser session there is no way
            // to know who a resident is, so none of them is served.
            AccountInviteService residentInvites = null;
            AccountTermsService residentTerms = null;
            AccountPasswordService residentPassword = null;
            AccountTwoFactorService residentTwoFactor = null;
            if (m_webSession != null && m_webSessionSettings.SignInPage)
                m_webSignIn = new WebSignInService(m_webSession, m_userDataBaseService, m_loginService, m_twoFactor, m_throttleCounters);
            if (m_webSession != null)
            {
                AccountCaller resident = new AccountCaller(m_webSession, m_loginService.CheckAccountPassword);
                residentInvites = new AccountInviteService(resident, m_signUpInvites, m_signUpSettings);
                residentTerms = new AccountTermsService(resident, m_terms);
                residentPassword = new AccountPasswordService(resident, m_userDataBaseService, m_loginService.Gate, m_twoFactor);
                if (m_twoFactor != null)
                    residentTwoFactor = new AccountTwoFactorService(resident, m_twoFactor, m_webSession.EndOtherSessions);
            }

            new AccountServiceRoutes(m_accountServiceSettings, m_signUpModes, m_signUp, m_applicationService, m_signUpSettings.AskNote, m_terms, m_webSession, residentInvites, residentTerms, residentPassword, residentTwoFactor, m_passwordReset, m_webSignIn).Register(m_httpServer);

            m_userManager.RegisterHandlers(m_httpServer);
            m_friendsModule.RegisterHandlers(m_httpServer);
            m_avatarAppearanceModule.RegisterHandlers(m_httpServer);
            m_messagesService.RegisterHandlers(m_httpServer);
            m_gridInfoService.RegisterHandlers(m_httpServer);
        }

        public override void ShutdownSpecific()
        {
            if (m_adminApi != null)
                Halcyon.AdminApi.Auth.AdminApiHosting.Detach(m_securityConfig);
            m_adminApi?.Dispose();
            m_inviteSweeper?.Dispose();
            if (m_webSession != null)
                Halcyon.Security.WebSessionEnding.Current = null;
            m_eventDispatcher.Close();
            // Last: the admin API's token store and the registry stand on it.
            m_sharedStore?.Dispose();
        }

        #region IUGAIMCore
        protected Dictionary<Type, object> m_moduleInterfaces = new Dictionary<Type, object>();

        /// <summary>
        /// Register an Module interface.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="iface"></param>
        public void RegisterInterface<T>(T iface)
        {
            lock (m_moduleInterfaces)
            {
                if (!m_moduleInterfaces.ContainsKey(typeof(T)))
                {
                    m_moduleInterfaces.Add(typeof(T), iface);
                }
            }
        }

        public bool TryGet<T>(out T iface)
        {
            if (m_moduleInterfaces.ContainsKey(typeof(T)))
            {
                iface = (T)m_moduleInterfaces[typeof(T)];
                return true;
            }
            iface = default(T);
            return false;
        }

        public T Get<T>()
        {
            return (T)m_moduleInterfaces[typeof(T)];
        }

        public BaseHttpServer GetHttpServer()
        {
            return m_httpServer;
        }
        #endregion

    }
}
