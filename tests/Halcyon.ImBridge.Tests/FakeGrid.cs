using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using OpenSim.Framework;
using XmlRpcCore;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The user server, the grid server and the regions, in process on free ports, speaking the XML-RPC the real ones speak (<c>get_user_by_name</c>, <c>get_user_by_uuid</c>,
    /// <c>get_agent_by_uuid</c>, <c>simulator_data_request</c>, <c>grid_instant_message</c>) at <c>/xmlrpc/&lt;method&gt;</c>. A test class, not a mock of an interface
    /// (AGENTS.md rule 2). Every region records the requests it was sent, parsed with the repository's own XML-RPC reader.
    /// </summary>
    internal sealed class FakeGrid : IDisposable
    {
        private readonly HttpListener m_listener = new HttpListener();
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        private readonly List<FakeRegion> m_regions = new List<FakeRegion>();

        public FakeGrid()
        {
            int port = FreePort();
            Url = "http://127.0.0.1:" + port;
            m_listener.Prefixes.Add(Url + "/");
            m_listener.Start();
            _ = Task.Run(Loop);
        }

        public string Url { get; }

        public ConcurrentDictionary<string, FakeUser> UsersByName { get; } = new ConcurrentDictionary<string, FakeUser>(StringComparer.OrdinalIgnoreCase);
        public ConcurrentDictionary<Guid, FakeUser> UsersById { get; } = new ConcurrentDictionary<Guid, FakeUser>();
        public ConcurrentDictionary<Guid, (bool Online, ulong Handle)> Agents { get; } = new ConcurrentDictionary<Guid, (bool, ulong)>();
        /// <summary>Handles the user server answers for an agent, one per lookup, before it falls back to <see cref="Agents"/> (an agent who moves between two lookups).</summary>
        public ConcurrentDictionary<Guid, ConcurrentQueue<ulong>> HandleSequence { get; } = new ConcurrentDictionary<Guid, ConcurrentQueue<ulong>>();
        public ConcurrentDictionary<ulong, FakeRegion> RegionsByHandle { get; } = new ConcurrentDictionary<ulong, FakeRegion>();
        public ConcurrentQueue<(string Method, Hashtable Data)> Calls { get; } = new ConcurrentQueue<(string, Hashtable)>();

        /// <summary>When set, the user server answers every call with the trust manager's "access denied".</summary>
        public bool DenyAccess { get; set; }

        /// <summary>When set, every call hangs until the test ends (a service that does not answer).</summary>
        public bool Hang { get; set; }

        public record FakeUser(Guid Id, string First, string Last);

        public FakeUser AddUser(string first, string last, Guid? id = null)
        {
            FakeUser user = new FakeUser(id ?? Guid.NewGuid(), first, last);
            UsersByName[first + " " + last] = user;
            UsersById[user.Id] = user;
            return user;
        }

        public FakeRegion AddRegion(ulong handle)
        {
            FakeRegion region = new FakeRegion(handle);
            RegionsByHandle[handle] = region;
            lock (m_regions)
                m_regions.Add(region);
            return region;
        }

        internal static int FreePort()
        {
            System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task Loop()
        {
            try
            {
                while (!m_stop.IsCancellationRequested)
                {
                    HttpListenerContext context = await m_listener.GetContextAsync();
                    _ = Task.Run(() => Handle(context));
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
            }
        }

        private async Task Handle(HttpListenerContext context)
        {
            try
            {
                string text;
                using (StreamReader reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    text = await reader.ReadToEndAsync();
                XmlRpcRequest request = XmlRpcWire.DeserializeRequest(text);
                Hashtable data = (Hashtable)request.ParamsGeneric[0];
                Calls.Enqueue((request.MethodName, data));

                if (Hang)
                {
                    await Task.Delay(Timeout.Infinite, m_stop.Token);
                    return;
                }

                Hashtable reply = Answer(request.MethodName, data);
                XmlRpcResponse response = new XmlRpcResponse { Value = reply };
                byte[] bytes = XmlRpcWire.SerializeToUtf8(response);
                context.Response.ContentType = "text/xml";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch (Exception e) when (e is IOException || e is HttpListenerException || e is OperationCanceledException || e is ObjectDisposedException)
            {
            }
        }

        private Hashtable Answer(string method, Hashtable data)
        {
            if (DenyAccess)
                return new Hashtable { ["error_type"] = "access_denied", ["error_desc"] = "Access is denied for this IP Endpoint" };

            switch (method)
            {
                case "get_user_by_name":
                    if (UsersByName.TryGetValue((string)data["avatar_name"], out FakeUser byName))
                        return Profile(byName);
                    return Unknown();
                case "get_user_by_uuid":
                    if (Guid.TryParse((string)data["avatar_uuid"], out Guid id) && UsersById.TryGetValue(id, out FakeUser byId))
                        return Profile(byId);
                    return Unknown();
                case "get_agent_by_uuid":
                    if (Guid.TryParse((string)data["avatar_uuid"], out Guid agent) && Agents.TryGetValue(agent, out var state))
                    {
                        if (HandleSequence.TryGetValue(agent, out ConcurrentQueue<ulong> sequence) && sequence.TryDequeue(out ulong moved))
                            state = (state.Online, moved);
                        return new Hashtable { ["handle"] = state.Handle.ToString(), ["session"] = Guid.NewGuid().ToString(), ["agent_online"] = state.Online ? "TRUE" : "FALSE" };
                    }
                    return Unknown();
                case "simulator_data_request":
                    if (RegionsByHandle.TryGetValue(Convert.ToUInt64((string)data["region_handle"]), out FakeRegion region))
                    {
                        return new Hashtable
                        {
                            ["sim_ip"] = "127.0.0.1", ["sim_port"] = "9000", ["remoting_port"] = "0", ["http_port"] = region.Port.ToString(),
                            ["region_locx"] = "1000", ["region_locy"] = "1000", ["region_UUID"] = Guid.NewGuid().ToString(), ["region_name"] = "Fake Region",
                            ["regionHandle"] = region.Handle.ToString(), ["product"] = "0",
                        };
                    }
                    return new Hashtable { ["error"] = "Sim does not exist" };
                default:
                    return new Hashtable { ["error"] = "unknown method" };
            }
        }

        private static Hashtable Unknown()
        {
            return new Hashtable { ["error_type"] = "unknown_user", ["error_desc"] = "The user requested is not in the database" };
        }

        private static Hashtable Profile(FakeUser user)
        {
            return new Hashtable { ["firstname"] = user.First, ["lastname"] = user.Last, ["uuid"] = user.Id.ToString(), ["profile_webloginkey"] = "secret-web-key", ["profile_about"] = "about" };
        }

        public void Dispose()
        {
            m_stop.Cancel();
            try
            {
                m_listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }
            lock (m_regions)
            {
                foreach (FakeRegion region in m_regions)
                    region.Dispose();
            }
        }
    }

    /// <summary>A region's <c>grid_instant_message</c> endpoint: records every message it is sent and answers <c>TRUE</c>, <c>FALSE</c> or nothing at all.</summary>
    internal sealed class FakeRegion : IDisposable
    {
        private readonly HttpListener m_listener = new HttpListener();
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();

        public FakeRegion(ulong handle)
        {
            Handle = handle;
            Port = FakeGrid.FreePort();
            m_listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            m_listener.Start();
            _ = Task.Run(Loop);
        }

        public ulong Handle { get; }
        public int Port { get; }

        /// <summary>The <c>success</c> the region answers with: <c>TRUE</c>, <c>FALSE</c>, or null to never answer.</summary>
        public string Success { get; set; } = "TRUE";

        public ConcurrentQueue<Hashtable> Messages { get; } = new ConcurrentQueue<Hashtable>();
        public ConcurrentQueue<string> RawBodies { get; } = new ConcurrentQueue<string>();

        private async Task Loop()
        {
            try
            {
                while (!m_stop.IsCancellationRequested)
                {
                    HttpListenerContext context = await m_listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequest(context));
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
            }
        }

        private async Task HandleRequest(HttpListenerContext context)
        {
            try
            {
                string text;
                using (StreamReader reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    text = await reader.ReadToEndAsync();
                RawBodies.Enqueue(text);
                XmlRpcRequest request = XmlRpcWire.DeserializeRequest(text);
                Messages.Enqueue((Hashtable)request.ParamsGeneric[0]);

                string success = Success;
                if (success == null)
                {
                    await Task.Delay(Timeout.Infinite, m_stop.Token);
                    return;
                }

                byte[] bytes = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse { Value = new Hashtable { ["success"] = success } });
                context.Response.ContentType = "text/xml";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch (Exception e) when (e is IOException || e is HttpListenerException || e is OperationCanceledException || e is ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            m_stop.Cancel();
            try
            {
                m_listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>The bridge's database, in memory: links, accounts and mutes a test sets, and a failure it can switch on.</summary>
    internal sealed class FakeImStore : ImStore
    {
        public FakeImStore() : base("Server=never-opened;Database=none;")
        {
        }

        public Dictionary<string, ImLink> LinksByAccount { get; } = new Dictionary<string, ImLink>();
        public Dictionary<Guid, AccountInfo> Accounts { get; } = new Dictionary<Guid, AccountInfo>();
        public HashSet<(Guid Recipient, Guid Sender)> Mutes { get; } = new HashSet<(Guid, Guid)>();
        public int AccountReads;
        public bool Down { get; set; }
        public List<Guid> Touched { get; } = new List<Guid>();

        public void AddActiveLink(Guid avatar, string account, LinkState state = LinkState.Active)
        {
            LinksByAccount[account] = new ImLink(avatar, account, state, 1, null, null, 0);
        }

        public override Task<ImLink> GetLinkByAccountAsync(string account, CancellationToken cancellationToken)
        {
            Fail();
            return Task.FromResult(LinksByAccount.TryGetValue(account, out ImLink link) ? link : null);
        }

        public override Task<ImLink> GetLinkByAvatarAsync(Guid avatarId, CancellationToken cancellationToken)
        {
            Fail();
            foreach (ImLink link in LinksByAccount.Values)
            {
                if (link.AvatarId == avatarId)
                    return Task.FromResult(link);
            }
            return Task.FromResult<ImLink>(null);
        }

        public override Task<bool> IsMutedAsync(Guid recipient, Guid sender, CancellationToken cancellationToken)
        {
            Fail();
            return Task.FromResult(Mutes.Contains((recipient, sender)));
        }

        public override Task<AccountInfo> GetAccountAsync(Guid id, CancellationToken cancellationToken)
        {
            Fail();
            Interlocked.Increment(ref AccountReads);
            return Task.FromResult(Accounts.TryGetValue(id, out AccountInfo info) ? info : null);
        }

        public override Task TouchLastUsedAsync(Guid avatarId, CancellationToken cancellationToken)
        {
            Fail();
            lock (Touched)
                Touched.Add(avatarId);
            return Task.CompletedTask;
        }

        private void Fail()
        {
            if (Down)
                throw new InvalidOperationException("the database is down (a test's)");
        }
    }

    /// <summary>A clock a test moves.</summary>
    internal sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return m_now;
        }

        public void Advance(TimeSpan by)
        {
            m_now += by;
        }
    }
}
