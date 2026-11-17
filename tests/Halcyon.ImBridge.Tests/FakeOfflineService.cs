using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The offline message service's JSON protocol (docs/offline-messages/api.md) as a test class: <c>store</c>, <c>claim</c> and <c>ack</c> under <c>/offline/v1/</c>, with the Bearer token, a
    /// mailbox per agent whose rows are leased by a claim (a claimed row is not handed out again until <see cref="LapseLeases"/>), deleted by an acknowledgement that names the claim, and
    /// released by one that lists them as failed. It keeps every request it saw, in order, so a test reads what the bridge sent and when.
    /// </summary>
    internal sealed class FakeOfflineService : IDisposable
    {
        public const string Token = "fake-offline-service-token-0123456789";

        public sealed class Row
        {
            public long Id;
            public Guid Agent;
            public JsonObject Message;
            public string ClaimId;
            public int Attempts;
        }

        public sealed record Seen(string Path, string Authorization, JsonObject Body, long Sequence);

        private readonly HttpListener m_listener = new HttpListener();
        private readonly object m_lock = new object();
        private readonly List<Row> m_rows = new List<Row>();
        private long m_nextId = 1;
        private long m_sequence;

        public int Port { get; } = FakeGrid.FreePort();
        public string Url { get { return "http://127.0.0.1:" + Port; } }
        public ConcurrentQueue<Seen> Requests { get; } = new ConcurrentQueue<Seen>();

        /// <summary>The most rows one claim leases (the service's <c>claim_batch</c>, 100).</summary>
        public int Batch { get; set; } = 100;

        /// <summary>A reason to refuse a store with (<c>mailbox_full</c>, <c>not_allowed</c>...), or null to store it.</summary>
        public Func<JsonObject, string> RefuseStoreWith { get; set; }

        /// <summary>Answers every <c>claim</c> with this status when it is not 200.</summary>
        public int ClaimStatus { get; set; } = 200;

        /// <summary>How long a <c>claim</c> takes to answer, per call in order (the last value repeats); empty is no delay.</summary>
        public List<TimeSpan> ClaimDelays { get; } = new List<TimeSpan>();

        private int m_claims;

        /// <summary>Answers every <c>ack</c> with this status when it is not 200 (the rows then keep their lease).</summary>
        public int AckStatus { get; set; } = 200;

        /// <summary>Answers every <c>store</c> with this status when it is not 200.</summary>
        public int StoreStatus { get; set; } = 200;

        public FakeOfflineService()
        {
            m_listener.Prefixes.Add(Url + "/");
            m_listener.Start();
            _ = Task.Run(Loop);
        }

        /// <summary>A message for an agent, as the service holds it. Returns the row's id.</summary>
        public long Add(Guid agent, string text, Guid? from = null, string fromName = "Bob Builder", Action<JsonObject> adjust = null)
        {
            JsonObject message = new JsonObject
            {
                ["fromAgentId"] = (from ?? Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b")).ToString(),
                ["fromAgentName"] = fromName,
                ["toAgentId"] = agent.ToString(),
                ["imSessionId"] = Guid.NewGuid().ToString(),
                ["regionId"] = Guid.Parse("99999999-8888-7777-6666-555555555555").ToString(),
                ["dialog"] = 0,
                ["fromGroup"] = false,
                ["message"] = text,
                ["offline"] = 1,
                ["position"] = new JsonObject { ["x"] = 1.5, ["y"] = 2.5, ["z"] = 3.5 },
                ["binaryBucket"] = "AQID",
                ["parentEstateId"] = 1,
                ["timestamp"] = 1700000000,
            };
            adjust?.Invoke(message);
            lock (m_lock)
            {
                long id = m_nextId++;
                m_rows.Add(new Row { Id = id, Agent = agent, Message = message });
                return id;
            }
        }

        public Row[] Rows(Guid agent)
        {
            lock (m_lock)
                return m_rows.Where(r => r.Agent == agent).ToArray();
        }

        /// <summary>The leases run out: every claimed row can be handed out again.</summary>
        public void LapseLeases()
        {
            lock (m_lock)
            {
                foreach (Row row in m_rows)
                    row.ClaimId = null;
            }
        }

        public Seen[] Calls(string path)
        {
            return Requests.Where(r => r.Path == path).ToArray();
        }

        private async Task Loop()
        {
            try
            {
                while (true)
                {
                    HttpListenerContext context = await m_listener.GetContextAsync().ConfigureAwait(false);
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
                string body;
                using (StreamReader reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    body = await reader.ReadToEndAsync().ConfigureAwait(false);
                JsonObject json = body.Length == 0 ? new JsonObject() : JsonNode.Parse(body).AsObject();
                string path = context.Request.Url.AbsolutePath;
                Requests.Enqueue(new Seen(path, context.Request.Headers["Authorization"], json, Interlocked.Increment(ref m_sequence)));

                if (context.Request.Headers["Authorization"] != "Bearer " + Token)
                {
                    await Reply(context, 401, new JsonObject { ["error"] = "unauthorized" }).ConfigureAwait(false);
                    return;
                }

                switch (path)
                {
                    case "/offline/v1/store":
                        await Store(context, json).ConfigureAwait(false);
                        break;
                    case "/offline/v1/claim":
                        await Claim(context, json).ConfigureAwait(false);
                        break;
                    case "/offline/v1/ack":
                        await Ack(context, json).ConfigureAwait(false);
                        break;
                    default:
                        await Reply(context, 401, new JsonObject { ["error"] = "unauthorized" }).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is IOException || e is JsonException || e is InvalidOperationException)
            {
                try { context.Response.Abort(); } catch (Exception) { }
            }
        }

        private async Task Store(HttpListenerContext context, JsonObject json)
        {
            if (StoreStatus != 200)
            {
                await Reply(context, StoreStatus, new JsonObject { ["error"] = "store_unavailable" }).ConfigureAwait(false);
                return;
            }

            string reason = RefuseStoreWith?.Invoke(json);
            if (reason != null)
            {
                await Reply(context, 200, new JsonObject { ["stored"] = false, ["reason"] = reason }).ConfigureAwait(false);
                return;
            }

            long id;
            lock (m_lock)
            {
                id = m_nextId++;
                m_rows.Add(new Row { Id = id, Agent = Guid.Parse((string)json["toAgentId"]), Message = (JsonObject)json.DeepClone() });
            }

            await Reply(context, 200, new JsonObject { ["stored"] = true, ["id"] = id }).ConfigureAwait(false);
        }

        private async Task Claim(HttpListenerContext context, JsonObject json)
        {
            if (ClaimStatus != 200)
            {
                await Reply(context, ClaimStatus, new JsonObject { ["error"] = "store_unavailable" }).ConfigureAwait(false);
                return;
            }

            int call = Interlocked.Increment(ref m_claims) - 1;
            if (ClaimDelays.Count > 0)
                await Task.Delay(ClaimDelays[Math.Min(call, ClaimDelays.Count - 1)]).ConfigureAwait(false);
            Guid agent = Guid.Parse((string)json["agentId"]);
            string claimId = Guid.NewGuid().ToString();
            JsonArray messages = new JsonArray();
            lock (m_lock)
            {
                foreach (Row row in m_rows.Where(r => r.Agent == agent && r.ClaimId == null).OrderBy(r => r.Id).Take(Batch))
                {
                    row.ClaimId = claimId;
                    row.Attempts++;
                    JsonObject message = (JsonObject)row.Message.DeepClone();
                    message["id"] = row.Id;
                    messages.Add(message);
                }
            }

            await Reply(context, 200, new JsonObject { ["claimId"] = claimId, ["messages"] = messages }).ConfigureAwait(false);
        }

        private async Task Ack(HttpListenerContext context, JsonObject json)
        {
            if (AckStatus != 200)
            {
                await Reply(context, AckStatus, new JsonObject { ["error"] = "store_unavailable" }).ConfigureAwait(false);
                return;
            }

            Guid agent = Guid.Parse((string)json["agentId"]);
            string claimId = (string)json["claimId"];
            long[] delivered = json["delivered"].AsArray().Select(n => (long)n).ToArray();
            long[] failed = json["failed"].AsArray().Select(n => (long)n).ToArray();
            int deleted = 0, released = 0;
            lock (m_lock)
            {
                foreach (Row row in m_rows.ToArray())
                {
                    if (row.Agent != agent || row.ClaimId != claimId)
                        continue;
                    if (delivered.Contains(row.Id))
                    {
                        m_rows.Remove(row);
                        deleted++;
                    }
                    else if (failed.Contains(row.Id))
                    {
                        row.ClaimId = null;
                        released++;
                    }
                }
            }

            await Reply(context, 200, new JsonObject { ["deleted"] = deleted, ["released"] = released }).ConfigureAwait(false);
        }

        private static async Task Reply(HttpListenerContext context, int status, JsonObject body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            context.Response.Close();
        }

        public void Dispose()
        {
            m_listener.Close();
        }
    }
}
