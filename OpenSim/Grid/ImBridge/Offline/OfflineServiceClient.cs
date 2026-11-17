using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Xmpp;
using log4net;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>
    /// The bridge's client of the offline message service (<c>docs/offline-messages/api.md</c>, brief 41 stage 2 item 1): <c>store</c>, <c>claim</c> and <c>ack</c> as JSON under
    /// <c>/offline/v1/</c> with <c>Authorization: Bearer</c> (the token is from the environment or a file, never in a URL and never logged). It is written the way the region's own client
    /// is (a second implementation of the same JSON contract: the bridge does not reference the region): each call has its own timeout (a store 5 seconds as the region's, a claim and an
    /// acknowledgement 10: the region waits at most 15 for the reply the claim is part of), a reply is read with a 4 MiB limit, and a store is <b>never retried</b> (it has no key: a
    /// retry of one that completed after the timeout would write the message twice). A failure of any kind is a result, never an exception: <see cref="StoreOutcome.Unavailable"/>, a null claim or
    /// a false acknowledgement; the log has the exception's <b>type</b>, never its message (which holds an address) and never a body.
    /// </summary>
    internal sealed class OfflineServiceClient : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(OfflineServiceClient));

        private const int MaxReplyBytes = 4 * 1024 * 1024;
        private const int MaxClaimMessages = 1000;
        private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(10);

        private readonly HttpClient m_http;
        private readonly string m_base;

        public OfflineServiceClient(string baseUrl, string token)
        {
            m_base = baseUrl.TrimEnd('/');
            m_http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            m_http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        public void Dispose()
        {
            m_http.Dispose();
        }

        private static ByteArrayContent Json(Action<Utf8JsonWriter> write)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
                    write(writer);

                ByteArrayContent content = new ByteArrayContent(buffer.ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return content;
            }
        }

        /// <summary>Posts a body and returns the reply's bytes (an <see cref="InvalidDataException"/> over the limit; the rest is not read). A status that is not a success is an exception.</summary>
        private async Task<byte[]> PostAsync(string path, ByteArrayContent content, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                limit.CancelAfter(timeout);
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_base + path) { Content = content })
                using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > MaxReplyBytes)
                        throw new InvalidDataException("reply too large");

                    using (Stream stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
                    using (MemoryStream buffer = new MemoryStream())
                    {
                        byte[] chunk = new byte[16384];
                        int read;
                        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, limit.Token).ConfigureAwait(false)) > 0)
                        {
                            if (buffer.Length + read > MaxReplyBytes)
                                throw new InvalidDataException("reply too large");
                            buffer.Write(chunk, 0, read);
                        }

                        return buffer.ToArray();
                    }
                }
            }
        }

        private static bool IsFailureOfTheCall(Exception e, CancellationToken caller)
        {
            return e is HttpRequestException || e is IOException || e is JsonException || e is InvalidOperationException || e is KeyNotFoundException || e is FormatException
                || e is OverflowException || e is ArgumentException || (e is OperationCanceledException && !caller.IsCancellationRequested);
        }

        /// <summary>
        /// Stores a message. <see cref="StoreOutcome.Stored"/> when the service said <c>stored:true</c>; <see cref="StoreOutcome.Refused"/> when it answered <c>stored:false</c> (the reason is the
        /// service's and is not passed on: a full mailbox is not news for a stranger); <see cref="StoreOutcome.Unavailable"/> for no answer. Never retried.
        /// </summary>
        public async Task<StoreOutcome> StoreAsync(OfflineIm im, CancellationToken cancellationToken)
        {
            try
            {
                using (ByteArrayContent body = Json(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("fromAgentId", im.FromAgentId.ToString("D"));
                    w.WriteString("fromAgentName", Stanzas.Clean(im.FromAgentName));
                    w.WriteString("toAgentId", im.ToAgentId.ToString("D"));
                    w.WriteNumber("dialog", im.Dialog);
                    w.WriteBoolean("fromGroup", im.FromGroup);
                    w.WriteString("message", Stanzas.Clean(im.Message));
                    w.WriteString("imSessionId", im.ImSessionId.ToString("D"));
                    w.WriteNumber("offline", im.Offline);
                    w.WriteStartObject("position");
                    w.WriteNumber("x", Finite(im.X));
                    w.WriteNumber("y", Finite(im.Y));
                    w.WriteNumber("z", Finite(im.Z));
                    w.WriteEndObject();
                    w.WriteString("binaryBucket", Convert.ToBase64String(im.BinaryBucket ?? Array.Empty<byte>()));
                    w.WriteNumber("parentEstateId", im.ParentEstateId);
                    w.WriteString("regionId", im.RegionId.ToString("D"));
                    w.WriteNumber("timestamp", im.Timestamp);
                    w.WriteEndObject();
                }))
                {
                    byte[] reply = await PostAsync("/offline/v1/store", body, StoreTimeout, cancellationToken).ConfigureAwait(false);
                    using (JsonDocument document = JsonDocument.Parse(reply))
                    {
                        JsonElement root = document.RootElement;
                        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stored", out JsonElement stored))
                            return StoreOutcome.Unavailable;
                        if (stored.ValueKind == JsonValueKind.True)
                            return StoreOutcome.Stored;
                        return stored.ValueKind == JsonValueKind.False ? StoreOutcome.Refused : StoreOutcome.Unavailable;
                    }
                }
            }
            catch (Exception e) when (IsFailureOfTheCall(e, cancellationToken))
            {
                Log.Warn("[IM BRIDGE] The offline service did not answer a store (" + e.GetType().Name + ").");
                return StoreOutcome.Unavailable;
            }
        }

        /// <summary>
        /// Claims an agent's waiting messages: a lease on up to the service's batch of them, in the order stored, with the lease's id. Null when the service did not answer or answered
        /// something that is not the contract (the rows, if any were leased, come back when the lease lapses). A message the bridge cannot build is in the claim with a null
        /// <see cref="ClaimedMessage.Im"/>, so it can be acknowledged failed.
        /// </summary>
        public async Task<Claim> ClaimAsync(Guid agent, CancellationToken cancellationToken)
        {
            try
            {
                using (ByteArrayContent body = Json(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("agentId", agent.ToString("D"));
                    w.WriteEndObject();
                }))
                {
                    byte[] reply = await PostAsync("/offline/v1/claim", body, ClaimTimeout, cancellationToken).ConfigureAwait(false);
                    using (JsonDocument document = JsonDocument.Parse(reply))
                    {
                        JsonElement root = document.RootElement;
                        string claimId = root.GetProperty("claimId").GetString();
                        if (String.IsNullOrEmpty(claimId))
                            throw new InvalidDataException("claimId");

                        List<ClaimedMessage> messages = new List<ClaimedMessage>();
                        foreach (JsonElement element in root.GetProperty("messages").EnumerateArray())
                        {
                            if (messages.Count >= MaxClaimMessages)
                                throw new InvalidDataException("too many messages");

                            // An element with no id has nothing to be acknowledged by: the whole reply is not the contract.
                            long id = element.GetProperty("id").GetInt64();
                            messages.Add(new ClaimedMessage(id, TryRead(element)));
                        }

                        return new Claim(claimId, messages);
                    }
                }
            }
            catch (Exception e) when (IsFailureOfTheCall(e, cancellationToken) || e is InvalidDataException)
            {
                Log.Warn("[IM BRIDGE] The offline service did not answer a claim, or the answer was not the contract (" + e.GetType().Name + ").");
                return null;
            }
        }

        /// <summary>
        /// Tells the service what became of a claim: the rows in <paramref name="delivered"/> are deleted, the ones in <paramref name="failed"/> are released. True when the service
        /// answered. A false answer costs nothing but a repeat: the rows keep their lease and are handed out again when it lapses.
        /// </summary>
        public async Task<bool> AckAsync(Guid agent, string claimId, IReadOnlyCollection<long> delivered, IReadOnlyCollection<long> failed, CancellationToken cancellationToken)
        {
            try
            {
                using (ByteArrayContent body = Json(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("agentId", agent.ToString("D"));
                    w.WriteString("claimId", claimId);
                    w.WriteStartArray("delivered");
                    foreach (long id in delivered)
                        w.WriteNumberValue(id);
                    w.WriteEndArray();
                    w.WriteStartArray("failed");
                    foreach (long id in failed)
                        w.WriteNumberValue(id);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }))
                {
                    await PostAsync("/offline/v1/ack", body, AckTimeout, cancellationToken).ConfigureAwait(false);
                    return true;
                }
            }
            catch (Exception e) when (IsFailureOfTheCall(e, cancellationToken) || e is InvalidDataException)
            {
                Log.Warn("[IM BRIDGE] The offline service did not answer an acknowledgement (" + e.GetType().Name + "); the messages come back when the lease lapses.");
                return false;
            }
        }

        private static double Finite(float value)
        {
            return Single.IsNaN(value) || Single.IsInfinity(value) ? 0.0 : value;
        }

        private static string RequiredString(JsonElement element, string name)
        {
            string value = element.GetProperty(name).GetString();
            if (String.IsNullOrEmpty(value))
                throw new InvalidDataException(name);
            return value;
        }

        /// <summary>A message as the service sent it, or null when it is not one the bridge can build (the service has no such rows by design; a row the toolkit wrote could be).</summary>
        private static OfflineIm TryRead(JsonElement e)
        {
            try
            {
                JsonElement position = e.GetProperty("position");
                string bucket = e.GetProperty("binaryBucket").GetString();
                return new OfflineIm(
                    Guid.Parse(RequiredString(e, "fromAgentId")),
                    e.GetProperty("fromAgentName").GetString() ?? String.Empty,
                    Guid.Parse(RequiredString(e, "toAgentId")),
                    checked((byte)e.GetProperty("dialog").GetInt32()),
                    e.GetProperty("fromGroup").GetBoolean(),
                    e.GetProperty("message").GetString() ?? String.Empty,
                    Guid.Parse(RequiredString(e, "imSessionId")),
                    checked((byte)e.GetProperty("offline").GetInt32()),
                    String.IsNullOrEmpty(bucket) ? Array.Empty<byte>() : Convert.FromBase64String(bucket),
                    e.GetProperty("parentEstateId").GetUInt32(),
                    Guid.Parse(RequiredString(e, "regionId")),
                    e.GetProperty("timestamp").GetUInt32(),
                    (float)position.GetProperty("x").GetDouble(),
                    (float)position.GetProperty("y").GetDouble(),
                    (float)position.GetProperty("z").GetDouble());
            }
            catch (Exception ex) when (ex is FormatException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is OverflowException || ex is ArgumentException || ex is InvalidDataException)
            {
                return null;
            }
        }
    }
}
