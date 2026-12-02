using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Scenes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>The body of <c>PUT /v1/running-regions/{id}/debug</c>: each switch is <c>true</c> to run and <c>false</c> to stop; a switch left out is not changed; at least one is given.</summary>
    public sealed record DebugSwitchesRequest(bool? Scripting, bool? Collisions, bool? Physics);

    /// <summary>The state of a running region's three switches (the answer of the <c>GET</c> and of the <c>PUT</c>): <c>true</c> is running.</summary>
    public sealed record DebugSwitchesState(bool Scripting, bool Collisions, bool Physics);

    /// <summary>
    /// The lag-storm lever (ADR 0037 "Console leftovers, 2026-11-18"; <c>regions:control</c>, and <c>diagnostics:read</c> for the read): switches one running region's <b>scripts</b>, <b>script collision events</b>
    /// and <b>physics</b> on or off, the typed form of the console's <c>debug scene</c>, through the one <see cref="Scene.SetSceneSwitches"/> the console and the estate's debug tab use. The state is the running
    /// scene's and is <b>not stored</b>: a region that starts again runs everything its settings allow. It loses no data (no object, script source or setting is changed; a script that is stopped and started again
    /// resumes from the state stored with its object, as it does when the region starts), so it takes no <c>confirm</c>: it is the emergency lever, and a guard in front of it would cost the seconds it is for.
    /// The audit line names the region and each switch changed (<c>op regions.debug.scripting-off.physics-off</c>), built from the three booleans, never from text.
    /// </summary>
    internal static class SimulatorDebugRoutes
    {
        private static readonly object s_gate = new object();

        public static void Map(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/{id}/debug", (string id, HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult(WithRegion(ctx, id, scene => TypedResults.Ok(State(scene))))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getRunningRegionDebug")
                .WithSummary("Whether a running region's scripts, script collision events and physics are running (true) or stopped (false). 404 region_not_found when this process is not running it.")
                .Produces<DebugSwitchesState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/debug", (string id, DebugSwitchesRequest body, HttpContext context, AdminOperations ops) => Put(ctx, id, body, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .WithName("setRunningRegionDebug")
                .WithSummary("The lag-storm lever: stops or starts one running region's scripts, script collision events and physics (any of the three, at least one; true is running). Takes effect now and is NOT stored: the region runs everything its settings allow when it starts again. Deletes nothing, so it takes no confirm. Setting the state a switch already has is fine (idempotent). Answers the new state of the three. Scripts are unloaded by the script engine on its own thread, so they are all stopped shortly after the answer.")
                .Produces<DebugSwitchesState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static IResult WithRegion(SimulatorContext ctx, string id, System.Func<Scene, IResult> found)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            return scene == null ? SimulatorOperationRoutes.NoSuchRegion() : found(scene);
        }

        private static DebugSwitchesState State(Scene scene)
        {
            return new DebugSwitchesState(scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled);
        }

        /// <summary>The operation's name for the audit line: <c>regions.debug</c> and one <c>switch-on</c> or <c>switch-off</c> per switch given, in a fixed order.</summary>
        internal static string OperationName(DebugSwitchesRequest body)
        {
            List<string> parts = new List<string> { "regions.debug" };
            if (body.Scripting != null)
                parts.Add("scripting-" + (body.Scripting.Value ? "on" : "off"));
            if (body.Collisions != null)
                parts.Add("collisions-" + (body.Collisions.Value ? "on" : "off"));
            if (body.Physics != null)
                parts.Add("physics-" + (body.Physics.Value ? "on" : "off"));
            return string.Join('.', parts);
        }

        private static Task<IResult> Put(SimulatorContext ctx, string id, DebugSwitchesRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null || (body.Scripting == null && body.Collisions == null && body.Physics == null))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give at least one of scripting, collisions and physics (true to run, false to stop)."));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            // Not idempotent through a key: a retried key would replay an old state over a lever that has been thrown since. The same body is idempotent by itself.
            OperationSpec spec = new OperationSpec(OperationName(body), scene.RegionInfo.RegionID.ToString(), RateClass.Write, Idempotent: false);
            return ops.RunAsync(context, spec, body, () =>
            {
                // One at a time: a partial body reads the other switches, and two of them must not interleave.
                lock (s_gate)
                {
                    scene.SetSceneSwitches(body.Scripting ?? scene.ScriptsEnabled, body.Collisions ?? scene.CollisionEventsEnabled, body.Physics ?? scene.PhysicsEnabled);
                    return Task.FromResult(OperationOutcome.Ok(State(scene)));
                }
            });
        }
    }
}
