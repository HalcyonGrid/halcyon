using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>The body of <c>.../agents/{agentId}/kick</c>: an optional text shown to the agent (an alert's rules).</summary>
    public sealed record KickRequest(string Message);

    /// <summary>The answer of a kick.</summary>
    public sealed record KickResult(bool Kicked);

    /// <summary>The body of <c>.../agents/{agentId}/teleport</c>: a region by name and a position in it.</summary>
    public sealed record TeleportRequest(string RegionName, int X, int Y, int Z);

    /// <summary>The answer of a teleport: the request was made; whether the destination exists is the grid's answer to the viewer.</summary>
    public sealed record TeleportResult(bool Requested);

    /// <summary>
    /// The <c>sessions</c> routes of a region process (ADR 0037, brief 43 stage 2; <c>sessions:write</c>): kick an agent from a region and teleport one. Each names the region and the agent by id, never by
    /// the console's selected region and never by a name or a substring (the console's <c>kick user</c> kicked every agent whose name <i>contained</i> the words). Only root agents: a child agent is the
    /// shadow of one that is elsewhere, and a bot is the bot manager's. The audit line carries the agent's id as <c>subject</c>, never the message.
    /// </summary>
    internal static class SimulatorSessionRoutes
    {
        public const int MaxCoordinate = 255;
        public const int MaxAltitude = 4000;
        public const int MaxRegionNameLength = 64;

        public static void Map(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("/{id}/agents/{agentId}/kick", (string id, string agentId, HttpContext context, AdminOperations ops, KickRequest body = null) => Kick(ctx, id, agentId, body, context, ops))
                .RequireScope(Scopes.SessionsWrite)
                .WithName("kickAgent")
                .WithSummary("Kicks one agent, by id, from one running region: the agent is told (with the message, or the default) and its circuit is closed on this side. 404 agent_not_found when it is not a root agent there.")
                .Produces<KickResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/agents/{agentId}/teleport", (string id, string agentId, TeleportRequest body, HttpContext context, AdminOperations ops) => Teleport(ctx, id, agentId, body, context, ops))
                .RequireScope(Scopes.SessionsWrite)
                .WithName("teleportAgent")
                .WithSummary("Force-teleports one agent, by id, to a region (by name) and a position: the agent is alerted and the teleport is requested. Whether the destination exists is the grid's answer to the viewer.")
                .Produces<TeleportResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static ScenePresence Agent(Scene scene, string agentId, out Guid id)
        {
            if (!Guid.TryParse(agentId, out id))
                return null;
            Guid wanted = id;
            return SimulatorOperationRoutes.RootAgents(scene).FirstOrDefault(p => p.UUID.Guid == wanted);
        }

        private static Task<IResult> Kick(SimulatorContext ctx, string id, string agentId, KickRequest body, HttpContext context, AdminOperations ops)
        {
            if (body?.Message != null)
            {
                string problem = AlertText.Problem(body.Message);
                if (problem != null)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("message: " + problem));
            }

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            Guid.TryParse(agentId, out Guid subject);
            return ops.RunAsync(context, new OperationSpec("sessions.kick", scene.RegionInfo.RegionID.ToString(), RateClass.Write, Subject: subject == Guid.Empty ? null : subject), body, () =>
            {
                ScenePresence agent = Agent(scene, agentId, out _);
                if (agent == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.AgentNotFound, "That agent is not in this region."));

                scene.KickAgent(agent, body?.Message);
                return Task.FromResult(OperationOutcome.Ok(new KickResult(true)));
            });
        }

        private static Task<IResult> Teleport(SimulatorContext ctx, string id, string agentId, TeleportRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: regionName, x, y and z."));
            string problem = AlertText.Problem(body.RegionName, MaxRegionNameLength);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("regionName: " + problem.Replace("the alert", "the name")));
            if (body.X < 0 || body.X > MaxCoordinate || body.Y < 0 || body.Y > MaxCoordinate || body.Z < 0 || body.Z > MaxAltitude)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("x and y are from 0 to " + MaxCoordinate + " and z from 0 to " + MaxAltitude + "."));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            Guid.TryParse(agentId, out Guid subject);
            return ops.RunAsync(context, new OperationSpec("sessions.teleport", scene.RegionInfo.RegionID.ToString(), RateClass.Write, Subject: subject == Guid.Empty ? null : subject), body, () =>
            {
                ScenePresence agent = Agent(scene, agentId, out _);
                if (agent == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.AgentNotFound, "That agent is not in this region."));

                scene.ForceTeleportAgent(agent, body.RegionName.Trim(), new Vector3(body.X, body.Y, body.Z));
                return Task.FromResult(OperationOutcome.Ok(new TeleportResult(true)));
            });
        }
    }
}
