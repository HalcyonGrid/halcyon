using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using log4net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using MySqlConnector;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// The routes of the offline message service's wire protocol, <c>/offline/v1/</c> (docs/offline-messages/api.md): <c>store</c>, <c>claim</c>, <c>ack</c>
    /// and the operator's <c>stats</c>. They are behind the region token already (the host checks it first). A request body is read through a size-limited
    /// reader and parsed with <c>System.Text.Json</c>; a reply is written by the serialiser, so no JSON or XML is built by joining strings; every refusal
    /// is a fixed body that names no field, no value and no cause; a database failure is a fixed <c>503</c> and one log line with the agent id and the
    /// exception's <b>type</b> (never its message, which carries SQL and the text being stored).
    /// </summary>
    internal static class OfflineEndpoints
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private const string LogTag = "OFFLINE MESSAGES";

        /// <summary>The largest request body: a store is at most a 2,048-byte text (up to six bytes an escape) and a 2,048-byte bucket as base64, far under this.</summary>
        public const int MaxBodyBytes = 64 * 1024;

        private static readonly JsonSerializerOptions s_options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        private static IResult Fixed(int status, string body)
        {
            return Results.Text(body, "application/json", null, status);
        }

        private static IResult BadRequest()
        {
            return Fixed(StatusCodes.Status400BadRequest, "{\"error\":\"bad_request\"}");
        }

        private static IResult StoreUnavailable()
        {
            return Fixed(StatusCodes.Status503ServiceUnavailable, "{\"error\":\"store_unavailable\"}");
        }

        public static void Map(IEndpointRouteBuilder app, OfflineStore store, OfflineSettings settings)
        {
            // Typed as Func<HttpContext, Task<IResult>>, never a bare lambda: a lambda whose body is a call that returns Task<IResult> (even an async one with
            // an expression body) converts to RequestDelegate, which drops the result and answers an empty 200.
            Func<HttpContext, Task<IResult>> storeHandler = context => Store(context, store);
            Func<HttpContext, Task<IResult>> claim = context => Claim(context, store);
            Func<HttpContext, Task<IResult>> ack = context => Ack(context, store, settings);
            Func<HttpContext, Task<IResult>> stats = context => Stats(context, store);
            app.MapPost("/offline/v1/store", storeHandler);
            app.MapPost("/offline/v1/claim", claim);
            app.MapPost("/offline/v1/ack", ack);
            app.MapGet("/offline/v1/stats", stats);
        }

        // The wire shapes of the replies (docs/offline-messages/api.md); the golden files pin them.

        private sealed record PositionReply(float X, float Y, float Z);

        // A message as a claim returns it: the message object of the protocol, with the id of its row, which an acknowledgement names.
        private sealed record ClaimedReply(long Id, string FromAgentId, string FromAgentName, string ToAgentId, int Dialog, bool FromGroup, string Message,
            string ImSessionId, int Offline, PositionReply Position, string BinaryBucket, long ParentEstateId, string RegionId, long Timestamp);

        private sealed record ClaimReply(string ClaimId, IReadOnlyList<ClaimedReply> Messages);

        private sealed record StoreReply(bool Stored, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Id,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string Reason);

        private sealed record AckReply(int Deleted, int Released);

        private sealed record StatsReply(long Stored, long Claimed, long Expired, long Exhausted);

        // ---- store ----

        private static async Task<IResult> Store(HttpContext context, OfflineStore store)
        {
            using (JsonDocument body = await ReadObject(context))
            {
                if (body == null || !TryReadMessage(body.RootElement, out OfflineMessage message))
                    return BadRequest();

                try
                {
                    StoreResult result = await store.StoreAsync(message, context.RequestAborted);
                    return Results.Json(new StoreReply(result.Stored, result.Stored ? result.Id : null, result.Stored ? null : result.Reason), s_options,
                        statusCode: StatusCodes.Status200OK);
                }
                catch (Exception e) when (IsDatabaseFailure(e, context))
                {
                    m_log.ErrorFormat("[{0}]: Store for agent {1} failed: {2}", LogTag, message.ToAgentId, Describe(e));
                    return StoreUnavailable();
                }
            }
        }

        private static bool TryReadMessage(JsonElement root, out OfflineMessage message)
        {
            message = null;
            if (!OfflineJson.TryGuid(root, "fromAgentId", out string from) || !OfflineJson.TryGuid(root, "toAgentId", out string to)
                || !OfflineJson.TryGuid(root, "imSessionId", out string session) || !OfflineJson.TryGuid(root, "regionId", out string region)
                || !OfflineJson.TryString(root, "message", null, out string text)
                || !OfflineJson.TryString(root, "fromAgentName", String.Empty, out string name)
                || !OfflineJson.TryString(root, "binaryBucket", String.Empty, out string bucket) || !OfflineJson.IsBase64(bucket)
                || !OfflineJson.TryBool(root, "fromGroup", false, out bool fromGroup)
                || !OfflineJson.TryLong(root, "dialog", 0, 0, 255, out long dialog) || !OfflineJson.TryLong(root, "offline", 0, 0, 255, out long offline)
                || !OfflineJson.TryLong(root, "parentEstateId", 0, 0, UInt32.MaxValue, out long estate) || !OfflineJson.TryLong(root, "timestamp", 0, 0, UInt32.MaxValue, out long timestamp))
                return false;

            MessagePosition position = new MessagePosition();
            if (root.TryGetProperty("position", out JsonElement p) && p.ValueKind != JsonValueKind.Null)
            {
                if (p.ValueKind != JsonValueKind.Object || !OfflineJson.TryFloat(p, "x", out float x) || !OfflineJson.TryFloat(p, "y", out float y) || !OfflineJson.TryFloat(p, "z", out float z))
                    return false;
                position = new MessagePosition { X = x, Y = y, Z = z };
            }

            message = new OfflineMessage
            {
                FromAgentId = from, ToAgentId = to, ImSessionId = session, RegionId = region, Message = text, FromAgentName = name, BinaryBucket = bucket,
                FromGroup = fromGroup, Dialog = (int)dialog, Offline = (int)offline, ParentEstateId = estate, Timestamp = timestamp, Position = position,
            };
            return true;
        }

        // ---- claim ----

        private static async Task<IResult> Claim(HttpContext context, OfflineStore store)
        {
            using (JsonDocument body = await ReadObject(context))
            {
                if (body == null || !OfflineJson.TryGuid(body.RootElement, "agentId", out string agentText))
                    return BadRequest();

                Guid agent = Guid.Parse(agentText);
                try
                {
                    ClaimResult claim = await store.ClaimAsync(agent, context.RequestAborted);
                    return Results.Json(new ClaimReply(claim.ClaimId, claim.Messages.Select(m => new ClaimedReply(m.Id, m.FromAgentId, m.FromAgentName, m.ToAgentId, m.Dialog,
                        m.FromGroup, m.Message, m.ImSessionId, m.Offline, new PositionReply(m.Position.X, m.Position.Y, m.Position.Z), m.BinaryBucket, m.ParentEstateId,
                        m.RegionId, m.Timestamp)).ToList()), s_options);
                }
                catch (Exception e) when (IsDatabaseFailure(e, context))
                {
                    m_log.ErrorFormat("[{0}]: Claim for agent {1} failed: {2}", LogTag, agent, Describe(e));
                    return StoreUnavailable();
                }
            }
        }

        // ---- acknowledge ----

        private static async Task<IResult> Ack(HttpContext context, OfflineStore store, OfflineSettings settings)
        {
            using (JsonDocument body = await ReadObject(context))
            {
                if (body == null || !OfflineJson.TryGuid(body.RootElement, "agentId", out string agentText) || !OfflineJson.TryGuid(body.RootElement, "claimId", out string claimId)
                    || !OfflineJson.TryIds(body.RootElement, "delivered", settings.ClaimBatch, out List<long> delivered)
                    || !OfflineJson.TryIds(body.RootElement, "failed", settings.ClaimBatch, out List<long> failed))
                    return BadRequest();

                Guid agent = Guid.Parse(agentText);
                try
                {
                    AckResult ack = await store.AckAsync(agent, claimId, delivered, failed, context.RequestAborted);
                    return Results.Json(new AckReply(ack.Deleted, ack.Released), s_options);
                }
                catch (Exception e) when (IsDatabaseFailure(e, context))
                {
                    m_log.ErrorFormat("[{0}]: Acknowledgement for agent {1} failed: {2}", LogTag, agent, Describe(e));
                    return StoreUnavailable();
                }
            }
        }

        // ---- the operator's counts ----

        private static async Task<IResult> Stats(HttpContext context, OfflineStore store)
        {
            try
            {
                OfflineCounts counts = await store.CountsAsync(context.RequestAborted);
                return Results.Json(new StatsReply(counts.Stored, counts.Claimed, counts.Expired, counts.Exhausted), s_options);
            }
            catch (Exception e) when (IsDatabaseFailure(e, context))
            {
                m_log.ErrorFormat("[{0}]: Counting the messages failed: {1}", LogTag, Describe(e));
                return StoreUnavailable();
            }
        }

        // ---- shared ----

        private static async Task<JsonDocument> ReadObject(HttpContext context)
        {
            byte[] body = await OfflineJson.ReadBodyAsync(context.Request.Body, MaxBodyBytes, context.RequestAborted);
            return body == null ? null : OfflineJson.ParseObject(body);
        }

        /// <summary>A failure of the database or of the caller's patience, not of the request: the fixed 503. A caller that hung up is no failure at all.</summary>
        private static bool IsDatabaseFailure(Exception e, HttpContext context)
        {
            if (e is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
                return false;
            return e is MySqlException || e is TimeoutException || e is OperationCanceledException || e is System.Data.Common.DbException || e is System.IO.IOException;
        }

        /// <summary>The exception's type and, for MySQL's own, its error number: enough to look up, nothing of the SQL, the values or the host.</summary>
        private static string Describe(Exception e)
        {
            return e is MySqlException mysql ? e.GetType().Name + " " + (int)mysql.ErrorCode : e.GetType().Name;
        }
    }
}
