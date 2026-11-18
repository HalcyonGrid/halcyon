using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>One owner of objects in a running region: the id, the name the user service gives it, how many objects (linksets) and how many prims (land impact) it owns here.</summary>
    public sealed record OwnerCount(string OwnerId, string Name, int Objects, int Prims);

    /// <summary>The answer of <c>GET /v1/running-regions/{id}/owners</c>: the owners with the most prims first, and whether more than <see cref="SimulatorDiagnosticsRoutes.MaxOwners"/> matched.</summary>
    public sealed record OwnerCountList(IReadOnlyList<OwnerCount> Owners, bool Truncated);

    public sealed record ObjectPosition(float X, float Y, float Z);

    /// <summary>The root prim of an object: what <c>show object</c> prints for a child prim's root.</summary>
    public sealed record ObjectRoot(string Id, uint LocalId, string Name, ObjectPosition Position);

    /// <summary>One part of an object, as <c>show object</c> prints it: id, local id, name, position in the region, whether it is the root, and the root.</summary>
    public sealed record ObjectView(string Id, uint LocalId, string Name, bool IsRoot, ObjectPosition Position, ObjectRoot Root);

    /// <summary>The names of the capabilities registered for an agent in a region, never their paths: a capability path is a bearer secret for the agent's session.</summary>
    public sealed record AgentCapabilities(string AgentId, IReadOnlyList<string> Capabilities);

    /// <summary>
    /// The diagnostics reads of a region process (ADR 0037, handoff brief 43 stage 4): <c>show owners</c>, <c>show object</c> and <c>show caps</c> as typed JSON, in the <c>running-regions</c> group
    /// next to <c>show users</c> and <c>show regions</c> (<see cref="SimulatorOperationRoutes"/>). Each reads one region by its id, never the console's selected region, and each is <c>diagnostics:read</c>.
    /// What none of them returns, by design: a capability path or URL (a bearer secret: <c>show caps</c> at the console prints them, this route returns the names only), an account's email, password
    /// hash or salt, a connection string, a token, or anything from <c>config get</c>. The name of an object and of an owner is data the residents typed or registered, and is what the in-world tools show too.
    /// </summary>
    internal static class SimulatorDiagnosticsRoutes
    {
        /// <summary>The most owners one answer lists; a region with more says so with <c>truncated</c>.</summary>
        public const int MaxOwners = 1000;

        /// <summary>The largest <c>minPrims</c> taken.</summary>
        public const int MaxMinPrims = 10_000_000;

        /// <summary>
        /// The most owners one request looks up the name of, in the order they are listed (most prims first). The user service may be a remote call (a miss in the region's profile cache is
        /// one to the user server), and the request thread waits for each, so a region with a thousand owners must not make a thousand of them. The rest are listed with their counts and
        /// <see cref="NotLookedUp"/> for a name; a profile that is cached costs nothing, so a second request names more only as the cache fills.
        /// </summary>
        public const int MaxNameLookups = 100;

        /// <summary>A second bound on the same work: after this long no more names are looked up in one request.</summary>
        private static readonly TimeSpan s_nameBudget = TimeSpan.FromSeconds(3);

        /// <summary>The name of an owner listed beyond <see cref="MaxNameLookups"/> (or the time budget): the owner's id is there, its name was not looked up.</summary>
        public const string NotLookedUp = "(name not looked up)";

        private const string UnknownOwner = "(Group-deeded, or unknown user)";

        public static void Map(RouteGroupBuilder group, SimulatorContext ctx)
        {
            SceneManager scenes = ctx.Scenes;

            group.MapGet("/{id}/owners", (string id, string minPrims, HttpContext context, AdminOperations ops) =>
                {
                    if (!TryMinPrims(minPrims, out int threshold))
                        return Task.FromResult<IResult>(OperationErrors.BadRequest("minPrims is a whole number from 0 to " + MaxMinPrims + "."));
                    return ops.ReadAsync(context, () => Task.FromResult(WithRegion(scenes, id, scene => TypedResults.Ok(Owners(scene, threshold)))));
                })
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("listRegionOwners")
                .WithSummary("The owners of objects in a running region, most prims first: id, name, objects and prims. minPrims (default 1) leaves out owners with fewer prims; at most 1000 are listed (truncated says if there were more).")
                .Produces<OwnerCountList>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapGet("/{id}/objects/{uuid}", (string id, string uuid, HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult(WithRegion(scenes, id, scene => Show(scene, uuid)))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getRegionObject")
                .WithSummary("One part of an object in a running region, by its UUID: name, local id, position and its root prim. 404 object_not_found when this region has no part with that id.")
                .Produces<ObjectView>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapGet("/{id}/agents/{agentId}/capabilities", (string id, string agentId, HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult(WithRegion(scenes, id, scene => Capabilities(scene, agentId)))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("listAgentCapabilities")
                .WithSummary("The names of the capabilities registered for an agent in a running region (a list, empty when none). Names only: a capability's path is a bearer secret for the agent's session and is never returned here. 404 agent_not_found when the agent is not in the region.")
                .Produces<AgentCapabilities>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static IResult WithRegion(SceneManager scenes, string id, Func<Scene, IResult> found)
        {
            Scene scene = SimulatorOperationRoutes.Find(scenes, id);
            return scene == null ? SimulatorOperationRoutes.NoSuchRegion() : found(scene);
        }

        private static bool TryMinPrims(string text, out int threshold)
        {
            threshold = 1;
            if (String.IsNullOrEmpty(text))
                return true;
            return Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out threshold) && threshold <= MaxMinPrims;
        }

        private static OwnerCountList Owners(Scene scene, int minPrims)
        {
            // Counted first and named after, so a region with many owners looks up the names of the ones it lists and no more.
            Dictionary<UUID, (int Objects, int Prims)> counts = new Dictionary<UUID, (int, int)>();
            foreach (EntityBase entity in scene.GetEntities())
            {
                if (entity is SceneObjectGroup group)
                {
                    counts.TryGetValue(group.OwnerID, out (int Objects, int Prims) held);
                    counts[group.OwnerID] = (held.Objects + 1, held.Prims + group.LandImpact);
                }
            }

            List<KeyValuePair<UUID, (int Objects, int Prims)>> matching = counts.Where(c => c.Value.Prims >= minPrims)
                .OrderByDescending(c => c.Value.Prims).ThenBy(c => c.Key.ToString(), StringComparer.Ordinal).ToList();
            int looked = 0;
            System.Diagnostics.Stopwatch spent = System.Diagnostics.Stopwatch.StartNew();
            List<OwnerCount> listed = matching.Take(MaxOwners).Select(c =>
            {
                string name = looked < MaxNameLookups && spent.Elapsed < s_nameBudget ? NameOf(scene, c.Key) : NotLookedUp;
                looked++;
                return new OwnerCount(c.Key.ToString(), name, c.Value.Objects, c.Value.Prims);
            }).ToList();
            return new OwnerCountList(listed, matching.Count > MaxOwners);
        }

        private static string NameOf(Scene scene, UUID owner)
        {
            // Only the name of the profile: the profile also holds an email and the password columns, which no route here reads.
            return scene.CommsManager.UserService.GetUserProfile(owner)?.Name ?? UnknownOwner;
        }

        private static IResult Show(Scene scene, string uuid)
        {
            SceneObjectPart part = Guid.TryParse(uuid, out Guid id) ? scene.GetSceneObjectPart(new UUID(id)) : null;
            if (part == null)
                return OperationErrors.Error(StatusCodes.Status404NotFound, OperationErrors.ObjectNotFound, "This region has no object part with that id.");

            SceneObjectPart root = part.ParentGroup?.RootPart ?? part;
            return TypedResults.Ok(new ObjectView(part.UUID.ToString(), part.LocalId, part.Name, part.ParentID == 0, Position(part),
                new ObjectRoot(root.UUID.ToString(), root.LocalId, root.Name, Position(root))));
        }

        private static ObjectPosition Position(SceneObjectPart part)
        {
            Vector3 at = part.AbsolutePosition;
            return new ObjectPosition(at.X, at.Y, at.Z);
        }

        private static IResult Capabilities(Scene scene, string agentId)
        {
            ScenePresence agent = Guid.TryParse(agentId, out Guid id) ? scene.GetScenePresences().FirstOrDefault(p => !p.IsDeleted && p.UUID.Guid == id) : null;
            if (agent == null)
                return OperationErrors.Error(StatusCodes.Status404NotFound, OperationErrors.AgentNotFound, "That agent is not in this region.");

            // The names of the handlers only: Caps.CapsHandlers.Caps is a list of names, and nothing here asks for a path or a URL.
            Halcyon.Framework.Communications.Capabilities.Caps caps = scene.RequestModuleInterface<ICapabilitiesModule>()?.GetCapsForUser(agent.UUID);
            string[] names = caps == null ? Array.Empty<string>() : caps.CapsHandlers.Caps.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            return TypedResults.Ok(new AgentCapabilities(agent.UUID.ToString(), names));
        }
    }
}
