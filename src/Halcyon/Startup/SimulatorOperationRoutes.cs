using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Content;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>One region this process is running, as <c>GET /v1/running-regions</c> shows it.</summary>
    public sealed record RunningRegion(string Id, string Name, uint LocationX, uint LocationY, int Port, string Maturity, int AgentCount);

    public sealed record RunningRegionList(IReadOnlyList<RunningRegion> Regions);

    /// <summary>One agent in a region: its id, its name, its kind (<c>root</c>, <c>child</c> or <c>bot</c>) and the region it is in, as <c>show users full</c> lists them, minus anything secret.</summary>
    public sealed record RegionAgent(string Id, string Name, string Kind, string RegionId);

    public sealed record RegionAgentList(IReadOnlyList<RegionAgent> Agents);

    /// <summary>The body of the three alert routes.</summary>
    public sealed record AlertRequest(string Message);

    /// <summary>How many agents an alert was handed to.</summary>
    public sealed record AlertResult(int Delivered);

    /// <summary>What the simulator's route groups share: the scenes, the process control and the region lifecycle.</summary>
    internal sealed class SimulatorContext
    {
        public SceneManager Scenes { get; init; }

        public ProcessControl Control { get; init; }

        public RegionLifecycle Lifecycle { get; init; }

        private ContentFolder m_content;

        /// <summary>The content folder of <c>[AdminApi] content_directory</c>. A context built without one (a test of other routes) makes a folder of its own under the temporary directory the first time a content route needs it.</summary>
        /// <summary>What an archive may make the process read (<c>[AdminApi] content_max_archive_mb</c> and <c>content_max_entry_mb</c>).</summary>
        public Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits Limits { get; init; } = Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits.Default;

        public ContentFolder Content
        {
            get { return m_content ??= new ContentFolder(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-content-" + Guid.NewGuid().ToString("N"))); }
            init { m_content = value; }
        }
    }

    /// <summary>
    /// The routes of a region process (ADR 0037, handoff brief 43 stages 1 and 2), in the simulator executable because they call the scenes and <c>Halcyon.AdminApi</c> cannot see them
    /// (ADR 0031): the <c>process</c> group (the library's, with the alert route added to it: a group is one path segment), and the <c>running-regions</c> group (what is
    /// running here, its agents, a general alert to a region and an alert to one agent). Every route takes an explicit region id, never the console's selected region.
    /// They act on the process that answers: a client addresses the region process it means, and no balancer may stand between.
    /// </summary>
    public static class SimulatorOperationRoutes
    {
        public const int MaxAlertLength = AlertText.MaxLength;

        public static IEnumerable<AdminApiRouteGroup> Groups(HalcyonBase halcyon)
        {
            AdminApiSettings settings = AdminApiSettings.FromConfig(halcyon.ConfigSource.Source);
            return Groups(halcyon.SceneManager, new ProcessControl
            {
                Name = halcyon.AdminProcessName,
                Version = VersionInfo.Version,
                StartedAt = halcyon.StartedAt,
                Regions = () => Regions(halcyon.SceneManager),
                Shutdown = () => halcyon.Shutdown(),
                Restart = () => halcyon.RestartProcess(),
                Alert = message => AlertEveryRegion(halcyon.SceneManager, message),
            }, RegionLifecycle.ForHalcyon(halcyon), new ContentFolder(settings.ResolvedContentDirectory()),
                new Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits(settings.ContentMaxArchiveMegabytes * 1024L * 1024, settings.ContentMaxEntryMegabytes * 1024L * 1024));
        }

        /// <summary>The groups for a scene manager and a process control: what the simulator serves, and what the tests build with fake delegates. <paramref name="lifecycle"/> null: a scene manager's own (offline closes the scene; nothing can be brought online).</summary>
        public static IEnumerable<AdminApiRouteGroup> Groups(SceneManager scenes, ProcessControl control, RegionLifecycle lifecycle = null, ContentFolder content = null, Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits limits = null)
        {
            SimulatorContext ctx = new SimulatorContext { Scenes = scenes, Control = control, Lifecycle = lifecycle ?? RegionLifecycle.ForScenes(scenes), Content = content, Limits = limits ?? Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits.Default };
            return new[]
            {
                ProcessRoutes.Group(control, group =>
                {
                    MapProcessAlerts(group, scenes, control);
                    SimulatorModerationRoutes.MapProcess(group, ctx);
                    SimulatorLifecycleRoutes.MapProcess(group, ctx);
                    SimulatorContentRoutes.MapProcess(group, ctx);
                }),
                RunningRegionsGroup(ctx),
                JobRoutes.JobsGroup(),
                JobRoutes.EventsGroup(),
            };
        }

        private static IReadOnlyList<ProcessRegion> Regions(SceneManager scenes)
        {
            return Snapshot(scenes).Select(s => new ProcessRegion(s.RegionInfo.RegionID.ToString(), s.RegionInfo.RegionName)).ToList();
        }

        internal static List<Scene> Snapshot(SceneManager scenes)
        {
            List<Scene> list = new List<Scene>();
            scenes.ForEachScene(list.Add);
            return list;
        }

        // ---- the process group's alert route ----

        private static void MapProcessAlerts(RouteGroupBuilder group, SceneManager scenes, ProcessControl control)
        {
            group.MapPost("/alerts", (AlertRequest body, HttpContext context, AdminOperations ops) =>
                {
                    IResult invalid = Validate(body);
                    if (invalid != null)
                        return Task.FromResult(invalid);

                    return ops.RunAsync(context, new OperationSpec("announce.process", control.Name, RateClass.Announce), body, () =>
                        Task.FromResult(OperationOutcome.Ok(new AlertResult(AlertScenes(Snapshot(scenes), body.Message)))));
                })
                .RequireScope(Scopes.AnnounceWrite)
                .WithName("alertProcess")
                .WithSummary("A general alert to every agent of every region this process runs. Acts on the process that answers; to alert several processes, call each.")
                .Produces<AlertResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        // ---- running regions ----

        public static AdminApiRouteGroup RunningRegionsGroup(SceneManager scenes)
        {
            return RunningRegionsGroup(new SimulatorContext { Scenes = scenes, Control = null, Lifecycle = RegionLifecycle.ForScenes(scenes) });
        }

        internal static AdminApiRouteGroup RunningRegionsGroup(SimulatorContext ctx)
        {
            SceneManager scenes = ctx.Scenes;
            return new AdminApiRouteGroup("running-regions", group =>
            {
                group.WithTags("running-regions");
                SimulatorLifecycleRoutes.MapOnline(group, ctx);
                SimulatorLifecycleRoutes.MapRegion(group, ctx);
                SimulatorSessionRoutes.Map(group, ctx);
                SimulatorModerationRoutes.MapRegion(group, ctx);
                SimulatorContentRoutes.MapRegion(group, ctx);
                SimulatorDiagnosticsRoutes.Map(group, ctx);
                SimulatorDebugRoutes.Map(group, ctx);
                SimulatorWindRoutes.Map(group, ctx);
                SimulatorCombatRoutes.Map(group, ctx);

                group.MapGet("", (HttpContext context, AdminOperations ops) =>
                        ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new RunningRegionList(Snapshot(scenes).Select(Describe).ToList())))))
                    .RequireScope(Scopes.RegionsRead)
                    .WithName("listRunningRegions")
                    .WithSummary("The regions this process is running now (not region definitions: those are /v1/regions).")
                    .Produces<RunningRegionList>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{id}", (string id, HttpContext context, AdminOperations ops) =>
                        ops.ReadAsync(context, () => Task.FromResult(WithRegion(scenes, id, scene => TypedResults.Ok(Describe(scene))))))
                    .RequireScope(Scopes.RegionsRead)
                    .WithName("getRunningRegion")
                    .WithSummary("One running region. 404 region_not_found when this process is not running it.")
                    .Produces<RunningRegion>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{id}/agents", (string id, HttpContext context, AdminOperations ops) =>
                        ops.ReadAsync(context, () => Task.FromResult(WithRegion(scenes, id, scene => TypedResults.Ok(new RegionAgentList(Agents(scene)))))))
                    .RequireScope(Scopes.DiagnosticsRead)
                    .WithName("listRegionAgents")
                    .WithSummary("The agents in a running region: id, name, kind (root, child or bot) and the region's id. Nothing else: no address, no session and no capability.")
                    .Produces<RegionAgentList>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/{id}/alerts", (string id, AlertRequest body, HttpContext context, AdminOperations ops) => AlertRegion(scenes, id, body, context, ops))
                    .RequireScope(Scopes.AnnounceWrite)
                    .WithName("alertRegion")
                    .WithSummary("A general alert to every agent of one running region.")
                    .Produces<AlertResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                        StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/{id}/agents/{agentId}/alerts", (string id, string agentId, AlertRequest body, HttpContext context, AdminOperations ops) => AlertAgent(scenes, id, agentId, body, context, ops))
                    .RequireScope(Scopes.AnnounceWrite)
                    .WithName("alertAgent")
                    .WithSummary("An alert to one agent, by id, in one running region. 404 agent_not_found when it is not a root agent there.")
                    .Produces<AlertResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                        StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static IResult WithRegion(SceneManager scenes, string id, Func<Scene, IResult> found)
        {
            Scene scene = Find(scenes, id);
            return scene == null ? NoSuchRegion() : found(scene);
        }

        internal static IResult NoSuchRegion()
        {
            return OperationErrors.Error(StatusCodes.Status404NotFound, OperationErrors.RegionNotFound, "This process is not running a region with that id.");
        }

        internal static Scene Find(SceneManager scenes, string id)
        {
            if (!Guid.TryParse(id, out Guid region))
                return null;
            return Snapshot(scenes).FirstOrDefault(s => s.RegionInfo.RegionID.Guid == region);
        }

        private static RunningRegion Describe(Scene scene)
        {
            string maturity = scene.RegionInfo.RegionSettings.Maturity == 1 ? "MATURE" : scene.RegionInfo.RegionSettings.Maturity == 2 ? "ADULT" : "PG";
            return new RunningRegion(scene.RegionInfo.RegionID.ToString(), scene.RegionInfo.RegionName, scene.RegionInfo.RegionLocX, scene.RegionInfo.RegionLocY,
                scene.RegionInfo.InternalEndPoint.Port, maturity, RootAgents(scene).Count);
        }

        internal static List<ScenePresence> RootAgents(Scene scene)
        {
            IBotManager bots = scene.RequestModuleInterface<IBotManager>();
            return scene.GetScenePresences().Where(p => !p.IsChildAgent && !p.IsDeleted && !p.IsInTransit && (bots == null || !bots.IsBot(p.UUID))).ToList();
        }

        private static IReadOnlyList<RegionAgent> Agents(Scene scene)
        {
            IBotManager bots = scene.RequestModuleInterface<IBotManager>();
            string region = scene.RegionInfo.RegionID.ToString();
            return scene.GetScenePresences().Where(p => !p.IsDeleted).Select(p =>
                new RegionAgent(p.UUID.ToString(), p.Firstname + " " + p.Lastname, bots != null && bots.IsBot(p.UUID) ? "bot" : p.IsChildAgent ? "child" : "root", region)).ToList();
        }

        // ---- alerts ----

        private static IResult Validate(AlertRequest body)
        {
            string problem = AlertText.Problem(body?.Message, MaxAlertLength);
            return problem == null ? null : OperationErrors.BadRequest("message: " + problem);
        }

        private static Task<IResult> AlertRegion(SceneManager scenes, string id, AlertRequest body, HttpContext context, AdminOperations ops)
        {
            IResult invalid = Validate(body);
            if (invalid != null)
                return Task.FromResult(invalid);
            Scene scene = Find(scenes, id);
            if (scene == null)
                return Task.FromResult(NoSuchRegion());

            return ops.RunAsync(context, new OperationSpec("announce.region", scene.RegionInfo.RegionID.ToString(), RateClass.Announce), body, () =>
                Task.FromResult(OperationOutcome.Ok(new AlertResult(AlertScenes(new List<Scene> { scene }, body.Message)))));
        }

        private static Task<IResult> AlertAgent(SceneManager scenes, string id, string agentId, AlertRequest body, HttpContext context, AdminOperations ops)
        {
            IResult invalid = Validate(body);
            if (invalid != null)
                return Task.FromResult(invalid);
            Scene scene = Find(scenes, id);
            if (scene == null)
                return Task.FromResult(NoSuchRegion());

            return ops.RunAsync(context, new OperationSpec("announce.agent", scene.RegionInfo.RegionID.ToString(), RateClass.Announce), body, () =>
            {
                ScenePresence agent = Guid.TryParse(agentId, out Guid agentGuid) ? RootAgents(scene).FirstOrDefault(p => p.UUID.Guid == agentGuid) : null;
                IDialogModule dialog = scene.RequestModuleInterface<IDialogModule>();
                if (agent == null || dialog == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.AgentNotFound, "That agent is not in this region."));

                dialog.SendAlertToUser(agent.UUID, body.Message);
                return Task.FromResult(OperationOutcome.Ok(new AlertResult(1)));
            });
        }

        /// <summary>Hands a general alert to every root agent of the scenes; how many.</summary>
        internal static int AlertScenes(IEnumerable<Scene> scenes, string message)
        {
            int delivered = 0;
            foreach (Scene scene in scenes)
            {
                IDialogModule dialog = scene.RequestModuleInterface<IDialogModule>();
                if (dialog == null)
                    continue;
                int agents = RootAgents(scene).Count;
                dialog.SendGeneralAlert(message);
                delivered += agents;
            }
            return delivered;
        }

        private static Task AlertEveryRegion(SceneManager scenes, string message)
        {
            AlertScenes(Snapshot(scenes), message);
            return Task.CompletedTask;
        }
    }
}
