using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>
    /// The body of <c>PUT /v1/running-regions/{id}/wind</c>: the settings of the region's wind, each a number; one left out is not changed; at least one is given. Strengths are in metres a second, directions in
    /// degrees, the rates are the models' own (how fast the wind and its flutter change).
    /// </summary>
    public sealed record WindSettingsRequest(
        double? AvgStrength, double? VarStrength, double? AvgDirection, double? VarDirection, double? RateChangeAloft, double? RateChangeFlutter, double? AvgWaterStrength, double? VarWaterStrength);

    /// <summary>The state of a running region's wind (the answer of the <c>GET</c> and of the <c>PUT</c>): the active wind model and each setting, null where that model has no such setting.</summary>
    public sealed record WindSettingsState(
        string Plugin, double? AvgStrength, double? VarStrength, double? AvgDirection, double? VarDirection, double? RateChangeAloft, double? RateChangeFlutter, double? AvgWaterStrength, double? VarWaterStrength);

    /// <summary>
    /// The operator's control of a running region's wind (ADR physics/0007 item 6; <c>regions:control</c>, and <c>diagnostics:read</c> for the read): the settings of the Zephyr model (the strength and its
    /// variation, the direction and its variation, the rates, and the strength of the sea's currents), which objects feel through the air model and the sea. It replaces the console's <c>wind</c> commands, which
    /// were deleted with the remote console. The settings are the running region's and are <b>not stored</b>: a region that starts again reads its <c>[Wind]</c> keys. A change takes effect at the model's next
    /// update (<c>wind_update_rate</c> frames, about three seconds by default). A model that has no such setting (a wind model of one field has no rates and no currents) refuses the request whole, naming the
    /// setting. It deletes nothing, so it takes no <c>confirm</c>. Scripted local sources of wind (a fan, a gust) are not built.
    /// </summary>
    internal static class SimulatorWindRoutes
    {
        private static readonly object s_gate = new object();

        /// <summary>The plugin's own name of each setting of the request, in the order the request lists them.</summary>
        private static readonly (string Setting, string Param, double Min, double Max)[] Settings =
        {
            ("avgStrength", "avgStrength", 0, 100),
            ("varStrength", "varStrength", 0, 100),
            ("avgDirection", "avgDirection", -360, 360),
            ("varDirection", "varDirection", 0, 360),
            ("rateChangeAloft", "rateChangeAloft", 0, 1000),
            ("rateChangeFlutter", "rateChangeFlutter", 0, 1000),
            ("avgWaterStrength", "avgWaterStrength", 0, 50),
            ("varWaterStrength", "varWaterStrength", 0, 50),
        };

        public static void Map(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/{id}/wind", (string id, HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult(WithWind(ctx, id, (scene, wind) => TypedResults.Ok(State(wind))))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getRunningRegionWind")
                .WithSummary("The settings of a running region's wind: the active wind model and the strength, direction and rates of its wind and the strength of the sea's currents (a number each, null where the model has no such setting). 404 region_not_found when this process is not running the region; 409 wind_disabled when its wind module is off.")
                .Produces<WindSettingsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/wind", (string id, WindSettingsRequest body, HttpContext context, AdminOperations ops) => Put(ctx, id, body, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .WithName("setRunningRegionWind")
                .WithSummary("Sets the wind of one running region: any of avgStrength and varStrength (m/s, 0 to 100), avgDirection (degrees, -360 to 360), varDirection (degrees, 0 to 360), rateChangeAloft and rateChangeFlutter (0 to 1000), avgWaterStrength and varWaterStrength (the sea's currents, m/s, 0 to 50); at least one, one left out is not changed. Objects feel the wind and the currents. Takes effect at the wind model's next update and is NOT stored: the region reads its [Wind] settings when it starts again. A setting the active model does not have refuses the whole request (400). Deletes nothing, so it takes no confirm. Answers the new settings.")
                .Produces<WindSettingsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static IResult WithWind(SimulatorContext ctx, string id, Func<Scene, IWindModule, IResult> found)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null) return SimulatorOperationRoutes.NoSuchRegion();

            IWindModule wind = scene.RequestModuleInterface<IWindModule>();
            if (wind == null || string.IsNullOrEmpty(wind.WindActiveModelPluginName))
                return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.WindDisabled, "This region's wind is switched off ([Wind] enabled), or its wind model could not be found.");

            return found(scene, wind);
        }

        private static WindSettingsState State(IWindModule wind)
        {
            string plugin = wind.WindActiveModelPluginName;
            HashSet<string> has = new HashSet<string>(wind.WindParamNames);
            double? Read(string name) => has.Contains(name) ? (double?)wind.WindParamGet(plugin, name) : null;
            return new WindSettingsState(plugin, Read("avgStrength"), Read("varStrength"), Read("avgDirection"), Read("varDirection"), Read("rateChangeAloft"), Read("rateChangeFlutter"),
                Read("avgWaterStrength"), Read("varWaterStrength"));
        }

        private static double?[] Values(WindSettingsRequest b)
        {
            return new[] { b.AvgStrength, b.VarStrength, b.AvgDirection, b.VarDirection, b.RateChangeAloft, b.RateChangeFlutter, b.AvgWaterStrength, b.VarWaterStrength };
        }

        /// <summary>The operation's name for the audit line: <c>regions.wind</c> and the name of each setting given, in a fixed order (never a value).</summary>
        internal static string OperationName(WindSettingsRequest body)
        {
            List<string> parts = new List<string> { "regions.wind" };
            double?[] values = Values(body);
            for (int i = 0; i < Settings.Length; i++)
                if (values[i] != null) parts.Add(Settings[i].Setting);
            return string.Join('.', parts);
        }

        private static Task<IResult> Put(SimulatorContext ctx, string id, WindSettingsRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give at least one setting of the wind."));
            double?[] values = Values(body);
            if (Array.TrueForAll(values, v => v == null))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give at least one setting of the wind (avgStrength, varStrength, avgDirection, varDirection, rateChangeAloft, rateChangeFlutter, avgWaterStrength, varWaterStrength)."));

            for (int i = 0; i < Settings.Length; i++)
            {
                if (values[i] == null) continue;
                double v = values[i].Value;
                if (!double.IsFinite(v) || v < Settings[i].Min || v > Settings[i].Max)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest(Settings[i].Setting + " is a number from " + Settings[i].Min + " to " + Settings[i].Max + "."));
            }

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            IWindModule wind = scene.RequestModuleInterface<IWindModule>();
            if (wind == null || string.IsNullOrEmpty(wind.WindActiveModelPluginName))
                return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.WindDisabled, "This region's wind is switched off ([Wind] enabled), or its wind model could not be found."));

            HashSet<string> has = new HashSet<string>(wind.WindParamNames);
            for (int i = 0; i < Settings.Length; i++)
            {
                if (values[i] != null && !has.Contains(Settings[i].Param))
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("The region's wind model (" + wind.WindActiveModelPluginName + ") has no setting " + Settings[i].Setting + "."));
            }

            // Not idempotent through a key: a retried key would replay an old setting over one that has been changed since. The same body is idempotent by itself.
            OperationSpec spec = new OperationSpec(OperationName(body), scene.RegionInfo.RegionID.ToString(), RateClass.Write, Idempotent: false);
            return ops.RunAsync(context, spec, body, () =>
            {
                lock (s_gate)
                {
                    string plugin = wind.WindActiveModelPluginName;
                    for (int i = 0; i < Settings.Length; i++)
                        if (values[i] != null) wind.WindParamSet(plugin, Settings[i].Param, (float)values[i].Value);
                    return Task.FromResult(OperationOutcome.Ok(State(wind)));
                }
            });
        }
    }
}
