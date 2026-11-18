using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>The answer to a store: stored, or refused with one of the service's reasons (<c>mailbox_full</c>, <c>rate_limited</c>, <c>too_large</c>, <c>not_allowed</c>, <c>unknown_recipient</c>).</summary>
    internal sealed class StoreAnswer
    {
        public bool Stored;
        public string Reason;
    }

    /// <summary>One message a claim returned: its row id and the message, or the id alone when the message could not be read (it is reported failed so the service releases it).</summary>
    internal sealed class ClaimedIm
    {
        public long Id;
        public GridInstantMessage Im;
    }

    internal sealed class ClaimAnswer
    {
        public string ClaimId;
        public List<ClaimedIm> Messages = new List<ClaimedIm>();

        /// <summary>
        /// Set when the reply was not what the contract says (a missing or wrong-typed field, not JSON, over the size limit): the whole claim is dropped, handled. The rows are leased and an
        /// attempt was counted, so the caller treats it like a claim whose answer was lost. The name of the exception type, never its text, which may hold part of the reply.
        /// </summary>
        public string BadReplyType;

        public bool IsBad { get { return BadReplyType != null; } }
    }

    /// <summary>
    /// The region's client of the built-in offline message service (brief 37 stage 3, <c>docs/offline-messages/api.md</c>): <c>store</c>, <c>claim</c> and <c>ack</c> as JSON under
    /// <c>/offline/v1/</c>, with <c>Authorization: Bearer</c> (the token is never in a URL and never logged). One <see cref="HttpClient"/> whose calls take their timeout from the caller's cancellation token (a store 5 s, a claim and an acknowledgement 20 s); replies are read with a
    /// 4 MiB limit; nothing here holds a lock or blocks a thread across a call. A non-success status or a transport failure is an exception (the caller logs its <b>type</b>, never the message, which holds an address),
    /// and a <c>store</c> is <b>never retried</b>: it has no key, so a retry of one that completed after the timeout would write the message twice.
    /// </summary>
    internal sealed class OfflineMessageServiceClient : IDisposable
    {
        /// <summary>The most bytes of a reply that are read (4 MiB): a claim's reply is at most 100 messages of a few kilobytes each, so a larger body is not the service's.</summary>
        internal const int MaxReplyBytes = 4 * 1024 * 1024;

        private readonly HttpClient m_http;
        private readonly string m_base;

        public OfflineMessageServiceClient(string baseUrl, string token, HttpMessageHandler handler)
        {
            m_base = baseUrl.TrimEnd('/');
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            // Each call has its own timeout, which the caller sets with a cancellation token (a store 5 s, a claim and an acknowledgement longer than the service's own statement timeout).
            m_http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            m_http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        public void Dispose()
        {
            m_http.Dispose();
        }

        /// <summary>Text for the serialiser: an unpaired surrogate (a script can make one) is replaced, since the writer throws on it and the message would be lost.</summary>
        internal static string Safe(string text)
        {
            if (String.IsNullOrEmpty(text))
                return text ?? String.Empty;

            StringBuilder cleaned = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (Char.IsHighSurrogate(c) && i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]))
                {
                    cleaned?.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }

                if (Char.IsSurrogate(c))
                {
                    cleaned = cleaned ?? new StringBuilder(text, 0, i, text.Length);
                    cleaned.Append('�');
                    continue;
                }

                cleaned?.Append(c);
            }

            return cleaned == null ? text : cleaned.ToString();
        }

        private static double Finite(float value)
        {
            return Single.IsNaN(value) || Single.IsInfinity(value) ? 0.0 : value;
        }

        private static ByteArrayContent Json(Action<Utf8JsonWriter> write)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
                {
                    write(writer);
                }

                ByteArrayContent content = new ByteArrayContent(buffer.ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return content;
            }
        }

        /// <summary>Posts a body and returns the reply's bytes, read with a limit of <see cref="MaxReplyBytes"/> (an <see cref="InvalidDataException"/> over it; the rest is not read).</summary>
        private async Task<byte[]> PostAsync(string path, ByteArrayContent content, CancellationToken cancellationToken)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_base + path) { Content = content })
            using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxReplyBytes)
                    throw new InvalidDataException("reply too large");

                using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                using (MemoryStream buffer = new MemoryStream())
                {
                    byte[] chunk = new byte[16384];
                    int read;
                    while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (buffer.Length + read > MaxReplyBytes)
                            throw new InvalidDataException("reply too large");
                        buffer.Write(chunk, 0, read);
                    }
                    return buffer.ToArray();
                }
            }
        }

        public async Task<StoreAnswer> StoreAsync(GridInstantMessage im, CancellationToken cancellationToken)
        {
            string message = Safe(im.message);
            ByteArrayContent body = Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("fromAgentId", im.fromAgentID.ToString());
                w.WriteString("fromAgentName", Safe(im.fromAgentName));
                w.WriteString("toAgentId", im.toAgentID.ToString());
                w.WriteNumber("dialog", im.dialog);
                w.WriteBoolean("fromGroup", im.fromGroup);
                w.WriteString("message", message);
                w.WriteString("imSessionId", im.imSessionID.ToString());
                w.WriteNumber("offline", im.offline);
                w.WriteStartObject("position");
                w.WriteNumber("x", Finite(im.Position.X));
                w.WriteNumber("y", Finite(im.Position.Y));
                w.WriteNumber("z", Finite(im.Position.Z));
                w.WriteEndObject();
                w.WriteString("binaryBucket", Convert.ToBase64String(im.binaryBucket ?? Array.Empty<byte>()));
                w.WriteNumber("parentEstateId", im.ParentEstateID);
                w.WriteString("regionId", im.RegionID.ToString());
                w.WriteNumber("timestamp", im.timestamp);
                w.WriteEndObject();
            });

            using (JsonDocument reply = JsonDocument.Parse(await PostAsync("/offline/v1/store", body, cancellationToken).ConfigureAwait(false)))
            {
                JsonElement root = reply.RootElement;
                bool stored = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("stored", out JsonElement s) && s.ValueKind == JsonValueKind.True;
                string reason = !stored && root.ValueKind == JsonValueKind.Object && root.TryGetProperty("reason", out JsonElement r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                return new StoreAnswer { Stored = stored, Reason = reason };
            }
        }

        public async Task<ClaimAnswer> ClaimAsync(UUID agent, CancellationToken cancellationToken)
        {
            ByteArrayContent body = Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("agentId", agent.ToString());
                w.WriteEndObject();
            });

            // A transport failure, a status that is not a success and a timeout throw: the caller has lost the claim. A reply that arrived and is not what the contract says is a
            // handled "bad reply", never an exception out of the parser.
            byte[] bytes;
            try
            {
                bytes = await PostAsync("/offline/v1/claim", body, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException e)
            {
                return new ClaimAnswer { BadReplyType = e.GetType().Name };
            }

            try
            {
                using (JsonDocument reply = JsonDocument.Parse(bytes))
                {
                    JsonElement root = reply.RootElement;
                    ClaimAnswer answer = new ClaimAnswer { ClaimId = RequiredString(root, "claimId") };
                    foreach (JsonElement element in root.GetProperty("messages").EnumerateArray())
                    {
                        // An element that is not an object, or has no id, makes the whole reply bad: there is nothing to acknowledge it by.
                        long id = element.GetProperty("id").GetInt64();
                        answer.Messages.Add(new ClaimedIm { Id = id, Im = TryRead(element) });
                    }

                    return answer;
                }
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is KeyNotFoundException || e is FormatException || e is OverflowException || e is InvalidDataException)
            {
                return new ClaimAnswer { BadReplyType = e.GetType().Name };
            }
        }

        private static string RequiredString(JsonElement element, string name)
        {
            string value = element.GetProperty(name).GetString();
            if (String.IsNullOrEmpty(value))
                throw new InvalidDataException(name);
            return value;
        }

        /// <summary>A message as the service sent it, or null when it is not one this region can build (the service has no such rows by design; a row the toolkit wrote could be).</summary>
        private static GridInstantMessage TryRead(JsonElement e)
        {
            try
            {
                GridInstantMessage im = new GridInstantMessage
                {
                    fromAgentID = Guid.Parse(RequiredString(e, "fromAgentId")),
                    fromAgentName = e.GetProperty("fromAgentName").GetString() ?? String.Empty,
                    toAgentID = Guid.Parse(RequiredString(e, "toAgentId")),
                    dialog = checked((byte)e.GetProperty("dialog").GetInt32()),
                    fromGroup = e.GetProperty("fromGroup").GetBoolean(),
                    message = e.GetProperty("message").GetString() ?? String.Empty,
                    imSessionID = Guid.Parse(RequiredString(e, "imSessionId")),
                    offline = checked((byte)e.GetProperty("offline").GetInt32()),
                    ParentEstateID = e.GetProperty("parentEstateId").GetUInt32(),
                    RegionID = Guid.Parse(RequiredString(e, "regionId")),
                    timestamp = e.GetProperty("timestamp").GetUInt32(),
                };
                JsonElement position = e.GetProperty("position");
                im.Position = new Vector3((float)position.GetProperty("x").GetDouble(), (float)position.GetProperty("y").GetDouble(), (float)position.GetProperty("z").GetDouble());
                string bucket = e.GetProperty("binaryBucket").GetString();
                im.binaryBucket = String.IsNullOrEmpty(bucket) ? new byte[0] : Convert.FromBase64String(bucket);
                return im;
            }
            catch (Exception ex) when (ex is FormatException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is OverflowException || ex is ArgumentException || ex is InvalidDataException)
            {
                return null;
            }
        }

        public async Task AckAsync(UUID agent, string claimId, IEnumerable<long> delivered, IEnumerable<long> failed, CancellationToken cancellationToken)
        {
            ByteArrayContent body = Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("agentId", agent.ToString());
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
            });

            await PostAsync("/offline/v1/ack", body, cancellationToken).ConfigureAwait(false);
        }
    }
}
