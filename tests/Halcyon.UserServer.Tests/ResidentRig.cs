using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.UserServer.Tests.WebSession;
using LibreMetaverse;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// A user data layer that knows several accounts, their agent rows and their names (what a session check reads) and whose password writer is a recording stand-in: the real
    /// <see cref="UserProfileManager.ResetUserPassword(UUID, string)"/> runs over it, so a test sees the one path a password change takes (the store's <c>SetUserPassword</c>, the cached profile, the browser sessions).
    /// </summary>
    internal sealed class ResidentUsers : UserProfileManager
    {
        /// <summary>The storage plugin: answers a password write by writing it down.</summary>
        public class Plugin : DispatchProxy
        {
            public ResidentUsers Owner;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == "SetUserPassword" && Owner != null)
                {
                    Owner.PasswordWrites.Add(((UUID)args[0], (string)args[3], (int)args[4]));
                    return Owner.StorePasswords;
                }

                return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
            }
        }

        public ResidentUsers()
            : base(null)
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Plugin>();
            ((Plugin)(object)plugin).Owner = this;
            AddPlugin(plugin);
        }

        public Dictionary<UUID, UserProfileData> Profiles { get; } = new Dictionary<UUID, UserProfileData>();

        public Dictionary<UUID, UserAgentData> Agents { get; } = new Dictionary<UUID, UserAgentData>();

        /// <summary>Every password write the layer made: the account, the Argon2id text (never the password), the scheme.</summary>
        public List<(UUID Account, string Hash, int Scheme)> PasswordWrites { get; } = new List<(UUID, string, int)>();

        public bool StorePasswords { get; set; } = true;

        public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
        {
            return Profiles.TryGetValue(uuid, out UserProfileData profile) ? profile : null;
        }

        /// <summary>Every account the layer read straight from storage (past the cache), in order.</summary>
        public List<UUID> StorageReads { get; } = new List<UUID>();

        public override UserProfileData GetUserProfileFromStorage(UUID uuid)
        {
            StorageReads.Add(uuid);
            return GetUserProfile(uuid, true);
        }

        public override UserAgentData ReadAgentSession(UUID agent)
        {
            return Agents.TryGetValue(agent, out UserAgentData data) ? data : null;
        }

        public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }

        public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }

        public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
    }

    /// <summary>
    /// What the tests of the account service's resident calls stand on (ADR 0051 decision 11, brief 123 item C4 stage 3): residents who are logged in (an agent row that is online), a real browser session service over
    /// the in-memory store, the <see cref="AccountCaller"/> that takes the resident from a session value and asks the password again, and a password check that says yes to one word and counts what it was asked.
    /// </summary>
    internal sealed class ResidentRig
    {
        public const string RightPassword = "the right password";

        public ManualTimeProvider Time { get; } = new ManualTimeProvider();

        public MemoryWebSessionStore Store { get; }

        public ResidentUsers Users { get; } = new ResidentUsers();

        public WebSessionService Sessions { get; }

        public AccountCaller Caller { get; }

        /// <summary>Every password check the caller made: the account, the word, the address it was counted under.</summary>
        public List<(UUID Account, string Password, IPAddress Address)> PasswordChecks { get; } = new List<(UUID, string, IPAddress)>();

        private readonly Dictionary<UUID, (string Session, string AntiForgery, UUID Login)> m_signedIn = new Dictionary<UUID, (string, string, UUID)>();

        public ResidentRig()
        {
            Store = new MemoryWebSessionStore(Time);
            WebSessionSettings settings = new WebSessionSettings { Enabled = true };
            WebSessionPreconditions conditions = new WebSessionPreconditions(settings, true, "https://grid.example.org", null, new FakeRegionHosts { Names = { "sim.example.org" } }, Time);
            Sessions = new WebSessionService(settings, Store, Users, conditions, Time);
            Caller = new AccountCaller(Sessions, (account, password, address) =>
            {
                PasswordChecks.Add((account.ID, password, address));
                return password == RightPassword;
            });
        }

        /// <summary>An account that is logged in (its agent row is online) and has a browser session; returns its id.</summary>
        public UUID Add(string first, string last, long created = 1)
        {
            UUID account = UUID.Random();
            UUID login = UUID.Random();
            Users.Profiles[account] = new UserProfileData { ID = account, FirstName = first, SurName = last, Created = (int)created, WebLoginKey = UUID.Random() };
            Users.Agents[account] = new UserAgentData { ProfileID = account, SessionID = login, AgentOnline = true };
            SignIn(account);
            return account;
        }

        /// <summary>Another browser session of the account (a sign-in token issued and exchanged): its value.</summary>
        public string SignIn(UUID account)
        {
            UUID login = Users.Agents[account].SessionID;
            WebSignIn token = Sessions.Issue(account, login);
            AccountServiceAnswer exchange = Sessions.Exchange(JsonDocument.Parse(JsonSerializer.Serialize(new { token = token.Token.Substring("token=".Length) })).RootElement.Clone());
            string session = (string)exchange.Fields["session"];
            if (!m_signedIn.ContainsKey(account))
                m_signedIn[account] = (session, (string)exchange.Fields["anti_forgery"], login);
            return session;
        }

        /// <summary>The first browser session of the account.</summary>
        public string SessionOf(UUID account)
        {
            return m_signedIn[account].Session;
        }

        /// <summary>True while the session value is good: what the pages' next check would say.</summary>
        public bool IsAlive(string session)
        {
            AccountServiceAnswer answer = Sessions.Check(JsonDocument.Parse(JsonSerializer.Serialize(new { session })).RootElement.Clone());
            return answer.Outcome == "ok";
        }

        /// <summary>A call's body: what the pages send, plus whatever the test adds. The password is the right one unless the test says otherwise.</summary>
        public JsonElement Body(UUID account, string action, object more = null, string password = RightPassword, string address = "203.0.113.9")
        {
            Dictionary<string, object> fields = new Dictionary<string, object> { ["action"] = action, ["session"] = SessionOf(account) };
            if (password != null)
                fields["password"] = password;
            if (address != null)
                fields["address"] = address;
            if (more != null)
            {
                foreach (System.Reflection.PropertyInfo property in more.GetType().GetProperties())
                    fields[property.Name] = property.GetValue(more);
            }
            return JsonDocument.Parse(JsonSerializer.Serialize(fields)).RootElement.Clone();
        }
    }
}
