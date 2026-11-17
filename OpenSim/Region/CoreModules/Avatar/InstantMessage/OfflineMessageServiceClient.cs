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
using OpenSim.Framework;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage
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
    }

    /// <summary>
    /// The region's client of the built-in offline message service (brief 37 stage 3, <c>docs/offline-messages/api.md</c>): <c>store</c>, <c>claim</c> and <c>ack</c> as JSON under
    /// <c>/offline/v1/</c>, with <c>Authorization: Bearer</c> (the token is never in a URL and never logged). One <see cref="HttpClient"/> with a timeout; nothing here holds a lock
    /// or blocks a thread across a call. A non-success status or a transport failure is an exception (the caller logs its <b>type</b>, never the message, which holds an address),
    /// and a <c>store</c> is <b>never retried</b>: it has no key, so a retry of one that completed after the timeout would write the message twice.
    /// </summary>
    internal sealed class OfflineMessageServiceClient : IDisposable
    {
        private readonly HttpClient m_http;
        private readonly string m_base;

        public OfflineMessageServiceClient(string baseUrl, string token, HttpMessageHandler handler, TimeSpan timeout)
        {
            m_base = baseUrl.TrimEnd('/');
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = timeout;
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

        private async Task<JsonDocument> PostAsync(string path, ByteArrayContent content, CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await m_http.PostAsync(m_base + path, content, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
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

            using (JsonDocument reply = await PostAsync("/offline/v1/store", body, cancellationToken).ConfigureAwait(false))
            {
                JsonElement root = reply.RootElement;
                bool stored = root.TryGetProperty("stored", out JsonElement s) && s.ValueKind == JsonValueKind.True;
                string reason = !stored && root.TryGetProperty("reason", out JsonElement r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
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

            using (JsonDocument reply = await PostAsync("/offline/v1/claim", body, cancellationToken).ConfigureAwait(false))
            {
                JsonElement root = reply.RootElement;
                ClaimAnswer answer = new ClaimAnswer { ClaimId = root.GetProperty("claimId").GetString() };
                foreach (JsonElement element in root.GetProperty("messages").EnumerateArray())
                {
                    long id = element.GetProperty("id").GetInt64();
                    answer.Messages.Add(new ClaimedIm { Id = id, Im = TryRead(element) });
                }

                return answer;
            }
        }

        /// <summary>A message as the service sent it, or null when it is not one this region can build (the service has no such rows by design; a row the toolkit wrote could be).</summary>
        private static GridInstantMessage TryRead(JsonElement e)
        {
            try
            {
                GridInstantMessage im = new GridInstantMessage
                {
                    fromAgentID = Guid.Parse(e.GetProperty("fromAgentId").GetString()),
                    fromAgentName = e.GetProperty("fromAgentName").GetString() ?? String.Empty,
                    toAgentID = Guid.Parse(e.GetProperty("toAgentId").GetString()),
                    dialog = (byte)e.GetProperty("dialog").GetInt32(),
                    fromGroup = e.GetProperty("fromGroup").GetBoolean(),
                    message = e.GetProperty("message").GetString() ?? String.Empty,
                    imSessionID = Guid.Parse(e.GetProperty("imSessionId").GetString()),
                    offline = (byte)e.GetProperty("offline").GetInt32(),
                    ParentEstateID = e.GetProperty("parentEstateId").GetUInt32(),
                    RegionID = Guid.Parse(e.GetProperty("regionId").GetString()),
                    timestamp = e.GetProperty("timestamp").GetUInt32(),
                };
                JsonElement position = e.GetProperty("position");
                im.Position = new Vector3((float)position.GetProperty("x").GetDouble(), (float)position.GetProperty("y").GetDouble(), (float)position.GetProperty("z").GetDouble());
                string bucket = e.GetProperty("binaryBucket").GetString();
                im.binaryBucket = String.IsNullOrEmpty(bucket) ? new byte[0] : Convert.FromBase64String(bucket);
                return im;
            }
            catch (Exception ex) when (ex is FormatException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is OverflowException)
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

            (await PostAsync("/offline/v1/ack", body, cancellationToken).ConfigureAwait(false)).Dispose();
        }
    }
}
