using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Data.MySQL;
using Halcyon.Security;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Estates
{
    public sealed record EstateSummaryModel(uint Id, string Name, string OwnerId, int Regions);

    /// <summary>One page of <c>GET /v1/estates</c>, by id. <see cref="Next"/> is the next offset, or null at the end.</summary>
    public sealed record EstateListModel(IReadOnlyList<EstateSummaryModel> Estates, int Offset, int Limit, int? Next);

    /// <summary>An estate: its owner, its managers and the regions the estate map puts in it.</summary>
    public sealed record EstateModel(uint Id, string Name, string OwnerId, IReadOnlyList<string> Managers, IReadOnlyList<string> Regions);

    /// <summary>The estate a region is in now and the one it was in (null: none).</summary>
    public sealed record EstateRegionResult(uint EstateId, string RegionId, uint? PreviousEstateId, string Revocation);

    public sealed record EstateOwnerRequest(string OwnerId);

    public sealed record EstateOwnerResult(uint EstateId, string OwnerId, string PreviousOwnerId, string Revocation);

    public sealed record EstateManagersRequest(List<string> Managers);

    public sealed record EstateManagersResult(uint EstateId, IReadOnlyList<string> Managers, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, string Revocation);

    /// <summary>
    /// What the user server gives the <c>estates</c> routes: the estate data layer (<see cref="MySQLEstateStore"/>, in the framework since ADR 0037 stage 3 so that this process reaches it) and whether an
    /// account exists. Concrete with delegates (AGENTS.md rule 2) so that the routes are tested with no database; <see cref="From"/> makes the real one.
    /// </summary>
    public sealed class EstateControl
    {
        public Func<int, int, IReadOnlyList<EstateSummary>> List { get; init; }

        public Func<uint, EstateDetail> Find { get; init; }

        public Func<Guid, bool> RegionKnown { get; init; }

        public Func<Guid, uint, EstateAssignment> Assign { get; init; }

        /// <summary>The regions of the estate that are registered with the grid (running): while there are any, the owner and the managers are not changed (<see cref="EstateRoutes"/>).</summary>
        public Func<uint, IReadOnlyList<Guid>> RunningRegions { get; init; }

        public Func<uint, Guid, Guid?> SetOwner { get; init; }

        public Func<uint, IReadOnlyList<Guid>, IReadOnlyList<Guid>> SetManagers { get; init; }

        public Func<Guid, bool> AccountExists { get; init; }

        public static EstateControl From(MySQLEstateStore store, Func<Guid, bool> accountExists)
        {
            return new EstateControl
            {
                List = store.ListEstates,
                Find = store.FindEstate,
                RegionKnown = store.RegionKnown,
                Assign = store.AssignRegion,
                RunningRegions = store.RunningRegions,
                SetOwner = store.SetOwner,
                SetManagers = store.SetManagers,
                AccountExists = accountExists,
            };
        }
    }

    /// <summary>
    /// The <c>estates</c> routes (ADR 0037, brief 43 stage 3; <c>estates:read</c>, <c>estates:write</c>), served by the user server: the minimum of ADR 0033 point 2.6, one operator call that puts a region in an estate,
    /// with a way to see the estates and to set an estate's owner and managers. They read and write the estate tables in the core database through the estate data layer (a column or a list at a time, never the whole
    /// estate), and a change of owner or manager revokes that account's admin API tokens, as the in-world editor does (<see cref="PrincipalInvalidation"/>). **Honesty:** a region that is running keeps the
    /// estate it loaded (its owner, its managers, the estate it is in) until it is taken offline and brought online again; the answers say so in the docs and the routes never reach into a region process.
    /// </summary>
    public static class EstateRoutes
    {
        public const string Tag = "estates";
        public const int DefaultPage = 50;

        public static AdminApiRouteGroup Group(EstateControl control)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));

            return new AdminApiRouteGroup("estates", group =>
            {
                group.WithTags(Tag);

                group.MapGet("", (int? offset, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (offset < 0 || offset > 100000 || limit < 1 || limit > MySQLEstateStore.MaxPage)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("limit is 1 to " + MySQLEstateStore.MaxPage + " and offset 0 to 100000."));
                        int skip = offset ?? 0;
                        int take = limit ?? DefaultPage;
                        return ops.ReadAsync(context, () =>
                        {
                            List<EstateSummaryModel> page = control.List(skip, take).Select(e => new EstateSummaryModel(e.Id, e.Name, e.Owner.ToString("D"), e.Regions)).ToList();
                            return Task.FromResult<IResult>(TypedResults.Ok(new EstateListModel(page, skip, take, page.Count == take ? skip + take : null)));
                        });
                    })
                    .RequireScope(Scopes.EstatesRead)
                    .WithName("listEstates")
                    .WithSummary("The estates by id, a page at a time (limit 1 to 200, default 50): id, name, owner and how many regions the estate map puts in each.")
                    .Produces<EstateListModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{id}", (string id, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TryEstate(id, out uint estate))
                            return Task.FromResult<IResult>(NoEstate());
                        return ops.ReadAsync(context, () =>
                        {
                            EstateDetail found = control.Find(estate);
                            return Task.FromResult<IResult>(found == null ? NoEstate() : TypedResults.Ok(Model(found)));
                        });
                    })
                    .RequireScope(Scopes.EstatesRead)
                    .WithName("getEstate")
                    .WithSummary("One estate: its name, owner, managers and the regions the estate map puts in it (at most 5000). Never the estate's other settings. 404 estate_not_found.")
                    .Produces<EstateModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{id}/regions/{regionId}", (string id, string regionId, HttpContext context, AdminOperations ops) => PutRegion(control, id, regionId, context, ops))
                    .RequireScope(Scopes.EstatesWrite)
                    .WithName("putRegionInEstate")
                    .WithSummary("Puts a region in an estate (replacing the estate it was in, if any). The region must be one the grid knows (a definition or an estate map entry): 404 region_not_found; 404 estate_not_found. A region that is running keeps the estate it loaded until it is taken offline and brought online again. Idempotent.")
                    .Produces<EstateRegionResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{id}/owner", (string id, EstateOwnerRequest body, HttpContext context, AdminOperations ops) => PutOwner(control, id, body, context, ops))
                    .RequireScope(Scopes.EstatesWrite)
                    .WithName("setEstateOwner")
                    .WithSummary("Sets an estate's owner to an account (404 user_not_found for one that does not exist). **409 estate_region_running while any region of the estate is registered with the grid** (a running region would write the old owner back at its next estate save): take it offline first. Both the old and the new owner's admin API tokens are revoked. A region that is running keeps the owner it loaded until it is taken offline and brought online again. Idempotent.")
                    .Produces<EstateOwnerResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{id}/managers", (string id, EstateManagersRequest body, HttpContext context, AdminOperations ops) => PutManagers(control, id, body, context, ops))
                    .RequireScope(Scopes.EstatesWrite)
                    .WithName("setEstateManagers")
                    .WithSummary("Replaces an estate's list of managers (0 to 100 accounts; 404 user_not_found for one that does not exist). **409 estate_region_running while any region of the estate is registered with the grid** (a running region would write its old managers back): take it offline first. The admin API tokens of every manager added or removed are revoked. A region that is running keeps the managers it loaded until it is taken offline and brought online again. Idempotent.")
                    .Produces<EstateManagersResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests,
                        StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static bool TryEstate(string text, out uint estate)
        {
            // An estate id is the database's: a whole number from 1. Not "+1", " 1" or "01" (the same estate under two spellings).
            estate = 0;
            return text != null && text.Length > 0 && text.Length <= 10 && text.All(c => c >= '0' && c <= '9') && text[0] != '0' && uint.TryParse(text, out estate) && estate > 0;
        }

        private static IResult NoEstate()
        {
            return OperationErrors.Error(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id.");
        }

        private static EstateModel Model(EstateDetail e)
        {
            return new EstateModel(e.Id, e.Name, e.Owner.ToString("D"), e.Managers.Select(m => m.ToString("D")).ToList(), e.Regions.Select(r => r.ToString("D")).ToList());
        }

        private static string Target(uint estate)
        {
            return "estate-" + estate;
        }

        /// <summary>Revokes the admin API tokens of each account and says only what is true: the worst of the outcomes (<c>failed</c>, <c>recorded</c>, <c>no_store</c>, <c>applied</c>) or <c>not_needed</c>.</summary>
        private static string Revoke(IEnumerable<Guid> accounts, string reason)
        {
            RevocationOutcome? worst = null;
            foreach (Guid account in accounts.Distinct().Where(a => a != Guid.Empty))
            {
                RevocationOutcome outcome = PrincipalInvalidation.User(new UUID(account), reason);
                if (worst == null || Rank(outcome) > Rank(worst.Value))
                    worst = outcome;
            }

            switch (worst)
            {
                case null: return "not_needed";
                case RevocationOutcome.Applied: return "applied";
                case RevocationOutcome.Recorded: return "recorded";
                case RevocationOutcome.NoStore: return "no_store";
                default: return "failed";
            }
        }

        private static int Rank(RevocationOutcome outcome)
        {
            switch (outcome)
            {
                case RevocationOutcome.Failed: return 3;
                case RevocationOutcome.Recorded: return 2;
                case RevocationOutcome.NoStore: return 1;
                default: return 0;
            }
        }

        /// <summary>
        /// A region process keeps the estate it loaded and writes <b>the whole row</b> (every column of <c>estate_settings</c>, and the manager list from its copy) at the next in-world estate save by anyone, so an
        /// owner or manager changed here while one of the estate's regions runs would be silently written back. Refused until the region is offline; null when none of the estate's regions is registered.
        /// </summary>
        private static OperationOutcome RunningRefusal(EstateControl control, uint estate)
        {
            IReadOnlyList<Guid> running = control.RunningRegions(estate);
            if (running == null || running.Count == 0)
                return null;
            return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.EstateRegionRunning,
                running.Count + " region(s) of this estate are registered with the grid, and a running region writes the owner and managers it loaded back at its next estate save. Take each offline first "
                + "(DELETE /v1/running-regions/{id} on its process), change the estate, then bring it online. Nothing was changed. (A region whose process crashed stays registered until it is brought online and offline again.)");
        }

        private static Task<IResult> PutRegion(EstateControl control, string id, string regionId, HttpContext context, AdminOperations ops)
        {
            if (!TryEstate(id, out uint estate))
                return Task.FromResult(NoEstate());
            if (!Guid.TryParseExact(regionId ?? String.Empty, "D", out Guid region) || region == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The region is a UUID (not the nil one)."));

            return ops.RunAsync(context, new OperationSpec("estates.region", Target(estate), RateClass.Write, Idempotent: false, Subject: region), null, () =>
            {
                if (control.Find(estate) == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));
                if (!control.RegionKnown(region))
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.RegionNotFound, "The grid knows no region with that id (it has no definition and has never run)."));

                EstateAssignment assigned = control.Assign(region, estate);
                if (!assigned.EstateFound)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));
                return Task.FromResult(OperationOutcome.Ok(new EstateRegionResult(estate, region.ToString("D"), assigned.Previous, "not_needed")));
            });
        }

        private static Task<IResult> PutOwner(EstateControl control, string id, EstateOwnerRequest body, HttpContext context, AdminOperations ops)
        {
            if (!TryEstate(id, out uint estate))
                return Task.FromResult(NoEstate());
            if (body == null || !Guid.TryParseExact(body.OwnerId ?? String.Empty, "D", out Guid owner) || owner == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give ownerId: the UUID of an account (not the nil one)."));

            return ops.RunAsync(context, new OperationSpec("estates.owner", Target(estate), RateClass.Write, Idempotent: false, Subject: owner), body, () =>
            {
                if (control.Find(estate) == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));
                OperationOutcome running = RunningRefusal(control, estate);
                if (running != null)
                    return Task.FromResult(running);
                if (!control.AccountExists(owner))
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.UserNotFound, "There is no account with that id."));

                Guid? previous = control.SetOwner(estate, owner);
                if (previous == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));

                // After the change is stored (PrincipalInvalidation's rule): the old and the new owner's role changed, as a manager's does in-world.
                string revocation = previous.Value == owner ? "not_needed" : Revoke(new[] { previous.Value, owner }, "estate " + estate + " owner changed");
                return Task.FromResult(OperationOutcome.Ok(new EstateOwnerResult(estate, owner.ToString("D"), previous.Value.ToString("D"), revocation)));
            });
        }

        private static Task<IResult> PutManagers(EstateControl control, string id, EstateManagersRequest body, HttpContext context, AdminOperations ops)
        {
            if (!TryEstate(id, out uint estate))
                return Task.FromResult(NoEstate());
            if (body?.Managers == null || body.Managers.Count > MySQLEstateStore.MaxManagers)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give managers: a list of 0 to " + MySQLEstateStore.MaxManagers + " account UUIDs."));

            List<Guid> managers = new List<Guid>();
            foreach (string text in body.Managers)
            {
                if (!Guid.TryParseExact(text ?? String.Empty, "D", out Guid manager) || manager == Guid.Empty)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("managers is a list of account UUIDs (not the nil one)."));
                if (!managers.Contains(manager))
                    managers.Add(manager);
            }

            return ops.RunAsync(context, new OperationSpec("estates.managers", Target(estate), RateClass.Write, Idempotent: false), body, () =>
            {
                if (control.Find(estate) == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));
                OperationOutcome running = RunningRefusal(control, estate);
                if (running != null)
                    return Task.FromResult(running);
                if (managers.Any(m => !control.AccountExists(m)))
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.UserNotFound, "A manager is not an account that exists. Nothing was changed."));

                IReadOnlyList<Guid> previous = control.SetManagers(estate, managers);
                if (previous == null)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.EstateNotFound, "There is no estate with that id."));

                List<Guid> added = managers.Except(previous).ToList();
                List<Guid> removed = previous.Except(managers).ToList();
                string revocation = Revoke(added.Concat(removed), "estate " + estate + " managers changed");
                return Task.FromResult(OperationOutcome.Ok(new EstateManagersResult(estate, managers.Select(m => m.ToString("D")).ToList(), added.Select(m => m.ToString("D")).ToList(),
                    removed.Select(m => m.ToString("D")).ToList(), revocation)));
            });
        }
    }
}
