using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Halcyon.OfflineMessages;
using Halcyon.ServiceHost;
using MySqlConnector;

namespace Halcyon.IntegrationTests
{
    /// <summary>What the offline message service's tests share: accounts, SQL, the message bodies, and the service in process on a free port.</summary>
    internal static class OfflineTestSupport
    {
        public const string Token = "offline-service-test-token-0123456789";

        /// <summary>An account the recipient check finds: one row of <c>users</c>, as another test of this project makes one.</summary>
        public static string CreateAccount()
        {
            string id = Guid.NewGuid().ToString();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES ('" + id + "', 'Offline', '" + id.Substring(0, 8) + "', 'h', '', 1, 1)");
            return id;
        }

        public static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        public static long Number(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        public static string Text(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    object value = command.ExecuteScalar();
                    return value == null || value is DBNull ? null : Convert.ToString(value);
                }
            }
        }

        public static long Rows(string agent)
        {
            return Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "'");
        }

        /// <summary>A store request: the message object of the wire protocol, every field set.</summary>
        public static JsonObject Message(string to, string text = "hello", int dialog = 0, string from = null, bool fromGroup = false, string name = "Sender Name", string bucket = "AAAA")
        {
            return new JsonObject
            {
                ["fromAgentId"] = from ?? Guid.NewGuid().ToString(),
                ["fromAgentName"] = name,
                ["toAgentId"] = to,
                ["dialog"] = dialog,
                ["fromGroup"] = fromGroup,
                ["message"] = text,
                ["imSessionId"] = Guid.NewGuid().ToString(),
                ["offline"] = 1,
                ["position"] = new JsonObject { ["x"] = 128.5, ["y"] = 64.25, ["z"] = 23.0 },
                ["binaryBucket"] = bucket,
                ["parentEstateId"] = 1,
                ["regionId"] = Guid.NewGuid().ToString(),
                ["timestamp"] = 1700000000,
            };
        }

        /// <summary>The offline message service, in process, listening on a free loopback port, with the real MySQL behind it.</summary>
        public sealed class Service : IDisposable
        {
            private readonly ServiceApp m_app;
            private readonly HttpClient m_client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

            public Service(Action<OfflineSettings> adjust)
            {
                Settings = new OfflineSettings
                {
                    Token = Token,
                    CoreConnectionString = HalcyonDatabase.CoreConnectionString,
                    ListenAddress = "127.0.0.1",
                    Port = 0,
                    // Every other test shares the database: nothing purges behind a test's back unless the test asks.
                    PurgeInterval = TimeSpan.FromHours(24),
                };
                adjust?.Invoke(Settings);
                m_app = ServiceProgram.CreateApp(OfflineService.Definition, Settings);
                m_app.Start();
                Url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1").TrimEnd('/');
            }

            public OfflineSettings Settings { get; }
            public string Url { get; }

            public async Task<(int Status, string Body)> Send(HttpMethod method, string path, string body, string token = Token)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(method, Url + path))
                {
                    if (token != null)
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    if (body != null)
                        request.Content = new StringContent(body, new UTF8Encoding(false), "application/json");
                    using (HttpResponseMessage response = await m_client.SendAsync(request))
                        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
                }
            }

            public Task<(int Status, string Body)> Post(string path, JsonNode body)
            {
                return Send(HttpMethod.Post, path, body.ToJsonString());
            }

            /// <summary>Stores a message and returns the parsed reply.</summary>
            public async Task<JsonNode> Store(JsonObject message)
            {
                var reply = await Post("/offline/v1/store", message);
                if (reply.Status != 200)
                    throw new InvalidOperationException("store answered " + reply.Status + ": " + reply.Body);
                return JsonNode.Parse(reply.Body);
            }

            public async Task<JsonNode> Claim(string agent)
            {
                var reply = await Post("/offline/v1/claim", new JsonObject { ["agentId"] = agent });
                if (reply.Status != 200)
                    throw new InvalidOperationException("claim answered " + reply.Status + ": " + reply.Body);
                return JsonNode.Parse(reply.Body);
            }

            public async Task<JsonNode> Ack(string agent, string claimId, IEnumerable<long> delivered, IEnumerable<long> failed = null)
            {
                var reply = await Post("/offline/v1/ack", new JsonObject
                {
                    ["agentId"] = agent,
                    ["claimId"] = claimId,
                    ["delivered"] = new JsonArray(delivered.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()),
                    ["failed"] = new JsonArray((failed ?? Enumerable.Empty<long>()).Select(i => (JsonNode)JsonValue.Create(i)).ToArray()),
                });
                if (reply.Status != 200)
                    throw new InvalidOperationException("ack answered " + reply.Status + ": " + reply.Body);
                return JsonNode.Parse(reply.Body);
            }

            public static long[] Ids(JsonNode claim)
            {
                return claim["messages"].AsArray().Select(m => m["id"].GetValue<long>()).ToArray();
            }

            public void Dispose()
            {
                m_client.Dispose();
                m_app.Dispose();
            }
        }
    }
}
