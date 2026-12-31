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
    /// The body of <c>PUT /v1/running-regions/{id}/combat</c>: the region's combat settings, each optional; one left out is not changed; at least one setting or one name in <c>unset</c> is given. The three bounds
    /// that are unset by default (<c>damageAdjustFloor</c>, <c>damageAdjustCeiling</c> and <c>healThrottle</c>) are put back to unset by naming them in <c>unset</c>.
    /// </summary>
    public sealed record CombatSettingsRequest(
        bool? EntireRegionDamage, bool? AllowDamage, bool? AllowDamageAdjust, bool? RestrictCombatLog, bool? RestoreHealth, double? InvulnerabilityTime, double? DamageThrottle, double? HealthRegenRate,
        int? DeathAction, double? DamageLimit, double? DamageAdjustFloor, double? DamageAdjustCeiling, double? HealThrottle, bool? ImpactDamage, string[] Unset);

    /// <summary>The state of a running region's combat settings (the answer of the <c>GET</c> and of the <c>PUT</c>): the two damage switches and the twelve settings; a bound that is not set is <c>null</c>.</summary>
    public sealed record CombatSettingsState(
        bool EntireRegionDamage, bool AllowDamage, bool AllowDamageAdjust, bool RestrictCombatLog, bool RestoreHealth, double InvulnerabilityTime, double DamageThrottle, double HealthRegenRate,
        int DeathAction, double DamageLimit, double? DamageAdjustFloor, double? DamageAdjustCeiling, double? HealThrottle, bool ImpactDamage);

    /// <summary>
    /// The operator's control of a running region's combat settings (ADR scripting/0010 point 13 and Amendments A5 to A7; <c>regions:control</c>, and <c>diagnostics:read</c> for the read): the region's two damage
    /// switches (the whole-region switch the estate window's "Allow Damage" sets, and the old setting that must be on for any damage), Second Life's eight settings and Halcyon's four <c>hal_</c> ones. A change is
    /// stored in the region's row of <c>regioncombat</c> and is live at once (<c>llGetEnv</c> and the region's own rules read it at each use); when a damage switch changes, the viewers are sent the region's flags again.
    /// It replaces the viewer's region console, which answers nothing (no remote console). It deletes nothing, so it takes no <c>confirm</c>.
    /// </summary>
    internal static class SimulatorCombatRoutes
    {
        private static readonly object s_gate = new object();

        private static readonly string[] Unsettable = { "damageAdjustFloor", "damageAdjustCeiling", "healThrottle" };

        public static void Map(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/{id}/combat", (string id, HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult(Read(ctx, id))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getRunningRegionCombat")
                .WithSummary("The combat settings of a running region: its two damage switches (entireRegionDamage, which the estate window's Allow Damage sets, and the old allowDamage setting that must be on for any damage), Second Life's eight settings (allowDamageAdjust, restrictCombatLog, restoreHealth, invulnerabilityTime, damageThrottle, healthRegenRate, deathAction, damageLimit) and Halcyon's four (damageAdjustFloor, damageAdjustCeiling, healThrottle, impactDamage); a bound that is not set is null. 404 region_not_found when this process is not running the region.")
                .Produces<CombatSettingsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/combat", (string id, CombatSettingsRequest body, HttpContext context, AdminOperations ops) => Put(ctx, id, body, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .WithName("setRunningRegionCombat")
                .WithSummary("Sets the combat settings of one running region: any of entireRegionDamage and allowDamage (the two damage switches: damage is on where allowDamage is on and either entireRegionDamage or the parcel's flag is), allowDamageAdjust, restrictCombatLog, restoreHealth, impactDamage (switches), invulnerabilityTime (seconds, 0 to 60), damageThrottle and damageLimit (0 or more; 0 is none), healthRegenRate (points a second, 0 to 100), deathAction (0 home, 1 the parcel's landing point, 2 the region's telehub, 3 nothing), damageAdjustFloor and damageAdjustCeiling (any number; the floor must not be above the ceiling), healThrottle (0 or more); at least one, one left out is not changed, and unset names the bounds to put back to unset (damageAdjustFloor, damageAdjustCeiling, healThrottle). The change is stored and takes effect at once; when a damage switch changes, every viewer is sent the region's flags again. Deletes nothing, so it takes no confirm. Answers the new settings.")
                .Produces<CombatSettingsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static IResult Read(SimulatorContext ctx, string id)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            return scene == null ? SimulatorOperationRoutes.NoSuchRegion() : TypedResults.Ok(State(scene));
        }

        private static CombatSettingsState State(Scene scene)
        {
            RegionCombatSettings s = scene.CombatSettings;
            return new CombatSettingsState(s.EntireRegionDamage, scene.RegionInfo.RegionSettings.AllowDamage, s.AllowDamageAdjust, s.RestrictCombatLog, s.RestoreHealth, s.InvulnerabilityTime, s.DamageThrottle,
                s.HealthRegenRate, s.DeathAction, s.DamageLimit, s.DamageAdjustFloor, s.DamageAdjustCeiling, s.HealThrottle, s.ImpactDamage);
        }

        /// <summary>The operation's name for the audit line: <c>regions.combat</c> and the name of each setting given, in a fixed order (never a value).</summary>
        internal static string OperationName(CombatSettingsRequest b)
        {
            List<string> parts = new List<string> { "regions.combat" };
            void Add(bool given, string name) { if (given) parts.Add(name); }
            Add(b.EntireRegionDamage != null, "entireRegionDamage");
            Add(b.AllowDamage != null, "allowDamage");
            Add(b.AllowDamageAdjust != null, "allowDamageAdjust");
            Add(b.RestrictCombatLog != null, "restrictCombatLog");
            Add(b.RestoreHealth != null, "restoreHealth");
            Add(b.InvulnerabilityTime != null, "invulnerabilityTime");
            Add(b.DamageThrottle != null, "damageThrottle");
            Add(b.HealthRegenRate != null, "healthRegenRate");
            Add(b.DeathAction != null, "deathAction");
            Add(b.DamageLimit != null, "damageLimit");
            Add(b.DamageAdjustFloor != null, "damageAdjustFloor");
            Add(b.DamageAdjustCeiling != null, "damageAdjustCeiling");
            Add(b.HealThrottle != null, "healThrottle");
            Add(b.ImpactDamage != null, "impactDamage");
            Add(b.Unset != null && b.Unset.Length > 0, "unset");
            return string.Join('.', parts);
        }

        /// <summary>The first thing wrong with a request, or null: nothing given, a number out of its range, an unset of a setting that cannot be unset or that is also given.</summary>
        private static string Refusal(CombatSettingsRequest b)
        {
            bool anyUnset = b.Unset != null && b.Unset.Length > 0;
            if (b.EntireRegionDamage == null && b.AllowDamage == null && b.AllowDamageAdjust == null && b.RestrictCombatLog == null && b.RestoreHealth == null && b.InvulnerabilityTime == null
                && b.DamageThrottle == null && b.HealthRegenRate == null && b.DeathAction == null && b.DamageLimit == null && b.DamageAdjustFloor == null && b.DamageAdjustCeiling == null
                && b.HealThrottle == null && b.ImpactDamage == null && !anyUnset)
                return "Give at least one setting of the combat rules (or name a bound in unset).";

            if (b.InvulnerabilityTime is double t && !(double.IsFinite(t) && t >= 0 && t <= 60))
                return "invulnerabilityTime is a number of seconds from 0 to 60.";
            if (b.DamageThrottle is double th && !(double.IsFinite(th) && th >= 0))
                return "damageThrottle is a number, 0 or more (0 is no throttle).";
            if (b.HealthRegenRate is double r && !(double.IsFinite(r) && r >= 0 && r <= 100))
                return "healthRegenRate is a number of points a second from 0 to 100.";
            if (b.DeathAction is int a && (a < 0 || a > 3))
                return "deathAction is 0 (home), 1 (the parcel's landing point), 2 (the region's telehub) or 3 (nothing).";
            if (b.DamageLimit is double l && !(double.IsFinite(l) && l >= 0))
                return "damageLimit is a number, 0 or more (0 is no limit).";
            if (b.DamageAdjustFloor is double f && !double.IsFinite(f))
                return "damageAdjustFloor is a number.";
            if (b.DamageAdjustCeiling is double c && !double.IsFinite(c))
                return "damageAdjustCeiling is a number.";
            if (b.HealThrottle is double h && !(double.IsFinite(h) && h >= 0))
                return "healThrottle is a number, 0 or more.";

            if (anyUnset)
            {
                foreach (string name in b.Unset)
                {
                    if (name == null || Array.IndexOf(Unsettable, name) < 0)
                        return "unset names damageAdjustFloor, damageAdjustCeiling or healThrottle: the other settings always have a value.";
                    if ((name == "damageAdjustFloor" && b.DamageAdjustFloor != null) || (name == "damageAdjustCeiling" && b.DamageAdjustCeiling != null) || (name == "healThrottle" && b.HealThrottle != null))
                        return name + " is both set and unset in one request.";
                }
            }
            return null;
        }

        private static Task<IResult> Put(SimulatorContext ctx, string id, CombatSettingsRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give at least one setting of the combat rules."));
            string refusal = Refusal(body);
            if (refusal != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(refusal));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            // Not idempotent through a key: a retried key would replay an old setting over one that has been changed since. The same body is idempotent by itself.
            OperationSpec spec = new OperationSpec(OperationName(body), scene.RegionInfo.RegionID.ToString(), RateClass.Write, Idempotent: false);
            return ops.RunAsync(context, spec, body, () =>
            {
                lock (s_gate)
                {
                    RegionCombatSettings now = scene.CombatSettings;
                    double? floor = Resulting(now.DamageAdjustFloor, body.DamageAdjustFloor, body.Unset, "damageAdjustFloor");
                    double? ceiling = Resulting(now.DamageAdjustCeiling, body.DamageAdjustCeiling, body.Unset, "damageAdjustCeiling");
                    if (floor.HasValue && ceiling.HasValue && floor.Value > ceiling.Value)
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "damageAdjustFloor must not be above damageAdjustCeiling."));

                    bool oldSettingChanges = body.AllowDamage.HasValue && body.AllowDamage.Value != scene.RegionInfo.RegionSettings.AllowDamage;
                    bool switchChanges = body.EntireRegionDamage.HasValue && body.EntireRegionDamage.Value != now.EntireRegionDamage;

                    bool stored = scene.ChangeCombatSettings(s =>
                    {
                        if (body.EntireRegionDamage.HasValue) s.EntireRegionDamage = body.EntireRegionDamage.Value;
                        if (body.AllowDamageAdjust.HasValue) s.AllowDamageAdjust = body.AllowDamageAdjust.Value;
                        if (body.RestrictCombatLog.HasValue) s.RestrictCombatLog = body.RestrictCombatLog.Value;
                        if (body.RestoreHealth.HasValue) s.RestoreHealth = body.RestoreHealth.Value;
                        if (body.InvulnerabilityTime.HasValue) s.InvulnerabilityTime = body.InvulnerabilityTime.Value;
                        if (body.DamageThrottle.HasValue) s.DamageThrottle = body.DamageThrottle.Value;
                        if (body.HealthRegenRate.HasValue) s.HealthRegenRate = body.HealthRegenRate.Value;
                        if (body.DeathAction.HasValue) s.DeathAction = body.DeathAction.Value;
                        if (body.DamageLimit.HasValue) s.DamageLimit = body.DamageLimit.Value;
                        s.DamageAdjustFloor = floor;
                        s.DamageAdjustCeiling = ceiling;
                        s.HealThrottle = Resulting(s.HealThrottle, body.HealThrottle, body.Unset, "healThrottle");
                        if (body.ImpactDamage.HasValue) s.ImpactDamage = body.ImpactDamage.Value;
                    });
                    if (!stored)
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The region's combat settings could not be stored, so nothing was changed."));

                    if (oldSettingChanges)
                    {
                        scene.RegionInfo.RegionSettings.AllowDamage = body.AllowDamage.Value;
                        scene.RegionInfo.RegionSettings.Save();
                    }

                    // The viewers show the damage icon from the region's flags: a change of either switch is told to everyone in the region.
                    if (oldSettingChanges || switchChanges)
                        scene.RequestModuleInterface<IEstateModule>()?.sendRegionInfoPacketToAll();

                    return Task.FromResult(OperationOutcome.Ok(State(scene)));
                }
            });
        }

        private static double? Resulting(double? current, double? given, string[] unset, string name)
        {
            if (given.HasValue)
                return given;
            return unset != null && Array.IndexOf(unset, name) >= 0 ? null : current;
        }
    }
}
