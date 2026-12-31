using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Regions;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.ImBridge.Admin;
using Halcyon.ImBridge.Data;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.Admin.Tests
{
    /// <summary>One account in memory for the admin API's login: the real password verifier, with cheap Argon2 parameters.</summary>
    internal sealed class MemoryAccounts
    {
        public const string AdminName = "Grid Owner";
        public const string AdminPassword = "correct horse battery";

        private static readonly PasswordVerifier Verifier = new PasswordVerifier(new Argon2idHasher(new Argon2Settings
        {
            MemoryKib = 256,
            Iterations = 1,
            Parallelism = 1,
            MaxConcurrent = 8,
        }));

        private readonly ConcurrentDictionary<UUID, UserProfileData> m_byId = new ConcurrentDictionary<UUID, UserProfileData>();
        private readonly ConcurrentDictionary<Guid, string[]> m_grants = new ConcurrentDictionary<Guid, string[]>();

        public MemoryAccounts()
        {
            Admin = Add("Grid", "Owner", AdminPassword);
            Grant(Admin, Scopes.AccountGrantable);
        }

        public UserProfileData Admin { get; }

        public UserProfileData Add(string first, string last, string password)
        {
            Verifier.HashNewPassword(password, out string phc, out string placeholder);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = first,
                SurName = last,
                Email = first.ToLowerInvariant() + "@example.org",
                PasswordHash = placeholder,
                PasswordMarker = placeholder,
                PasswordHash2 = phc,
                PasswordScheme = 1,
                PasswordSalt = string.Empty,
            };
            m_byId[profile.ID] = profile;
            return profile;
        }

        public void Grant(UserProfileData profile, IEnumerable<string> scopes)
        {
            m_grants[profile.ID.Guid] = scopes.Distinct().ToArray();
        }

        private static UserProfileData Copy(UserProfileData profile)
        {
            if (profile == null)
                return null;
            return new UserProfileData
            {
                ID = profile.ID,
                FirstName = profile.FirstName,
                SurName = profile.SurName,
                Email = profile.Email,
                PasswordHash = profile.PasswordHash,
                PasswordMarker = profile.PasswordMarker,
                PasswordHash2 = profile.PasswordHash2,
                PasswordScheme = profile.PasswordScheme,
                PasswordSalt = profile.PasswordSalt,
            };
        }

        public AdminAccounts Accounts()
        {
            return new AdminAccounts(
                (first, last) => Copy(m_byId.Values.FirstOrDefault(p => string.Equals(p.FirstName, first, StringComparison.OrdinalIgnoreCase) && string.Equals(p.SurName, last, StringComparison.OrdinalIgnoreCase))),
                id => Copy(m_byId.TryGetValue(id, out UserProfileData p) ? p : null),
                (profile, password) => Verifier.Check(profile, password).Outcome,
                () => Verifier.CheckUnknownAccount(),
                id => Array.Empty<EstateRole>(),
                id => m_grants.TryGetValue(id, out string[] scopes) ? scopes : Array.Empty<string>());
        }
    }

    /// <summary>The real route groups of the admin API, as the user server and the bridge serve them, over databases that are not there.</summary>
    internal static class RealApi
    {
        private const string Unreachable = "Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=none;ConnectionTimeout=1";

        private sealed class NoStorageUsers : UserProfileManager
        {
            public NoStorageUsers() : base(null)
            {
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        /// <summary>auth and tokens, on accounts in memory: what a login and a service token need, and nothing that needs a database.</summary>
        public static IEnumerable<AdminApiRouteGroup> LoginAndTokens(MemoryAccounts accounts, AdminApiSettings settings)
        {
            AdminLogin login = new AdminLogin(accounts.Accounts(), settings) { FailureFloor = TimeSpan.FromMilliseconds(50) };
            login.Limits = login.Limits with { DelayMax = TimeSpan.Zero };
            return new[] { AuthRoutes.Group(login), TokenRoutes.Group() };
        }

        /// <summary>
        /// Every group a process of the grid serves: the user server's (auth, tokens, the access, account and region definition routes), the grid settings, the estates, the diagnostics and the bridge's
        /// <c>im</c>. The routes reach no database unless a request gets as far as one; nothing here sends one.
        /// </summary>
        public static IEnumerable<AdminApiRouteGroup> Everything()
        {
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup>(LoginAndTokens(new MemoryAccounts(), new AdminApiSettings()));
            groups.AddRange(AccessRoutes.Groups(new MemoryAccounts().Accounts(), new MySQLAdminAccess(Unreachable),
                group =>
                {
                    AccountRoutes.Map(group, new NoStorageUsers(), new MySQLAdminAccounts(Unreachable));
                    AccountChangeRoutes.Map(group, new NoStorageUsers(), new MySQLAdminAccounts(Unreachable), new Halcyon.Framework.Names.NameGuard(new MySQLNameStore(Unreachable), new Halcyon.Framework.Names.NamePolicySettings()), _ => null);
                    Halcyon.AdminApi.Grid.LogoffRoutes.Map(group, (user, message) => Halcyon.AdminApi.Grid.LogoffResult.Done);
                    Halcyon.AdminApi.Grid.UserTermsRoutes.Map(group, user => null);
                    Halcyon.AdminApi.Grid.WebSessionRoutes.Map(group, user => 0);
                    Halcyon.AdminApi.Grid.TwoFactorRoutes.Map(group, new Halcyon.AdminApi.Grid.TwoFactorControl { Read = user => null, Lacking = (user, held) => null, Reset = user => false, ForgetComputers = user => 0, ConfirmedAccounts = () => System.Array.Empty<System.Guid>() });
                    Halcyon.AdminApi.Grid.PasswordResetRoutes.Map(group, new Halcyon.AdminApi.Grid.PasswordResetControl { Enabled = () => true, Issue = (user, held, by) => null, Cancel = (user, held) => null });
                    Halcyon.AdminApi.Auth.CredentialsRoutes.Map(group, new Halcyon.AdminApi.Auth.CredentialsControl { Enabled = () => true, Check = request => null });
                }));
            // The grid's settings: the user server's (login, the two lists) and the grid server's (registration) are one group named grid, each serving its own routes; every route is described here.
            groups.Add(Halcyon.AdminApi.Grid.GridRoutes.Group("test-9000",
                new Halcyon.AdminApi.Grid.LoginSettingsControl { Read = () => new Halcyon.AdminApi.Grid.LoginSettingsModel(0, string.Empty), Update = (level, text) => { } },
                new Halcyon.AdminApi.Grid.LocationListControl { Read = () => System.Array.Empty<string>(), Set = list => { } },
                new Halcyon.AdminApi.Grid.LocationListControl { Read = () => System.Array.Empty<string>(), Set = list => { } },
                () => true, enabled => { },
                new Halcyon.AdminApi.Grid.SignUpControl { Read = () => System.Array.Empty<string>(), Set = modes => { } },
                new Halcyon.AdminApi.Grid.TermsControl { Read = () => new Halcyon.AdminApi.Grid.TermsModel(null, System.Array.Empty<string>()), Set = version => { } },
                new Halcyon.AdminApi.Grid.GridCountsControl { Read = () => null }));
            groups.Add(RegionRoutes.Group(new MySQLRegionDefinitions(Unreachable)));
            groups.Add(Halcyon.AdminApi.Estates.EstateRoutes.Group(new Halcyon.AdminApi.Estates.EstateControl()));
            groups.Add(Halcyon.AdminApi.Names.NameRoutes.Group(new Halcyon.Data.MySQL.MySQLNameStore(Unreachable), new Halcyon.Framework.Names.NameGuard(new Halcyon.Data.MySQL.MySQLNameStore(Unreachable), new Halcyon.Framework.Names.NamePolicySettings())));
            groups.Add(Halcyon.AdminApi.SignUp.SignUpRoutes.Group(new Halcyon.Data.MySQL.SignUpInviteStore(Unreachable), new Halcyon.Data.MySQL.SignUpApplicationStore(Unreachable)));
            groups.Add(ImRoutes.Group(new ImStore(Unreachable)));

            // The process's log and its level: described, not read, so no console appender is needed.
            groups.Add(Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.Group(null));

            // A region process's typed operations: process, running-regions, jobs and events. The scenes and the process's controls are not needed to describe them.
            groups.AddRange(SimulatorOperationRoutes.Groups(new Halcyon.Region.Framework.Scenes.SceneManager(), new Halcyon.AdminApi.Operations.ProcessControl
            {
                Name = "simulator-9000",
                Version = "test",
                StartedAt = DateTimeOffset.UtcNow,
                Shutdown = () => { },
                Restart = () => { },
            }));
            return groups;
        }

        /// <summary>The document a process serving every group describes itself with.</summary>
        public static async Task<JsonDocument> OpenApiOfEverything()
        {
            AdminApiServer server = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }, Everything());
            try
            {
                server.Start();
                using HttpClient http = new HttpClient { BaseAddress = new Uri(server.Addresses.First()), Timeout = TimeSpan.FromSeconds(30) };
                return JsonDocument.Parse(await http.GetStringAsync(AdminApiServer.OpenApiPath));
            }
            finally
            {
                server.Dispose();
            }
        }
    }
}
