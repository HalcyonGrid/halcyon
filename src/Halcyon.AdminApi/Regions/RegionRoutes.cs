using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;

namespace Halcyon.AdminApi.Regions
{
    /// <summary>
    /// The <c>regions</c> route group (ADR 0020 point 2, handoff brief 11 stage 2): <b>region definitions</b>, the rows of <c>region_definitions</c> (core upgrade 8), and
    /// nothing about running regions (brief 43's <c>/v1/running-regions</c> is a process's own and never confused with a row). Create, read, search, update and delete a
    /// definition; <c>GET /v1/regions/by-port/{port}</c>, which a region process uses to read its own (and which can answer as the website toolkit's region XML,
    /// <c>?format=regionxml</c>); and <c>POST /v1/regions/{id}/tokens</c>, which makes the <c>region:self</c> token such a process holds. Served wherever <c>auth</c> is
    /// (the user server), by <see cref="AdminApiHosting.AccessGroups"/>.
    ///
    /// <para><b>The scopes.</b> <c>regions:read</c> reads, <c>regions:write</c> writes; <c>region:self</c> (never a login's, never in a service token made through
    /// <c>POST /v1/tokens</c>) reads the definitions of <b>one port</b> and nothing else: its token carries the port (<see cref="PrincipalDocument.RegionPort"/>) and
    /// <c>by-port</c> compares it. Making a region token needs <c>tokens:admin</c> and holding <c>regions:read</c>, so it gives away less than its maker holds.</para>
    ///
    /// <para><b>Honesty.</b> Deleting or changing a definition changes the row. A region already running keeps what it loaded: it reads its definition when it starts.
    /// Nothing here touches a region's content, the grid server's own record of it, or an estate. An audit line names the caller and the definition by id and never a name,
    /// an address or a value.</para>
    /// </summary>
    public static class RegionRoutes
    {
        public const string Tag = "regions";

        public const string RegionXmlFormat = "regionxml";

        private const string DeleteNote = "Only the definition was deleted. A running region keeps what it loaded at start-up, its content and the grid's record of it are untouched, and a region process that starts later with this definition's port finds none.";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <param name="definitions">The region definitions in the core database.</param>
        /// <param name="names">The look-alike policy (handoff brief 62, part B): a region's name is unique by skeleton among the regions and is not a reserved pattern unless the caller asks for the override and holds
        /// <c>names:override</c>. Null: no check (a test double).</param>
        public static AdminApiRouteGroup Group(MySQLRegionDefinitions definitions, NameGuard names = null)
        {
            if (definitions == null)
                throw new ArgumentNullException(nameof(definitions));

            return new AdminApiRouteGroup("regions", group =>
            {
                group.WithTags(Tag);

                group.MapPost("", (CreateRegionRequest body, HttpContext context) => Create(definitions, names, body, context))
                    .RequireScope(Scopes.RegionsWrite)
                    .WithName("createRegion")
                    .WithSummary("Creates a region definition: name (2 to 32 characters), locationX, locationY, internalPort (UDP) and externalHost are required; id (the region's UUID, to keep an existing region's), internalAddress, httpPort (the process's http_listener_port, default internalPort), ownerId, the prim limits, product, access, outsideIp (an IPv4 address or a DNS name the region resolves each time it registers with the grid server; empty for none) and enabled are optional. 409 when the name, the location or the external host and port are taken.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapGet("", (string name, int? offset, int? limit) => Search(definitions, name, offset, limit))
                    .RequireScope(Scopes.RegionsRead)
                    .WithName("searchRegions")
                    .WithSummary("Region definitions, a page at a time (limit 1 to 200, default 50; offset 0 to 100000), ordered by name; name narrows to the names that begin with it.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/by-port/{port}", (string port, string host, string format, HttpContext context) => ByPort(definitions, port, host, format, context))
                    .RequireAnyScope(Scopes.RegionsRead, Scopes.RegionSelf)
                    .WithName("getRegionsByPort")
                    .WithSummary("The definitions of the process whose HTTP listener is on the port (and external host, if given), disabled ones included; with format=regionxml, only the enabled ones, as the website toolkit's region XML. A region:self token may read only its own port (403 otherwise). 404 when nothing is defined for the port.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{id}", (string id) => Get(definitions, id))
                    .RequireScope(Scopes.RegionsRead)
                    .WithName("getRegion")
                    .WithSummary("One region definition by id.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{id}", (string id, UpdateRegionRequest body, HttpContext context) => Update(definitions, names, id, body, context))
                    .RequireScope(Scopes.RegionsWrite)
                    .WithName("updateRegion")
                    .WithSummary("Changes the fields given (the others keep their value; the id cannot change). Set enabled to false to keep a region offline across a restart. A running region keeps what it loaded. The name is checked only when it changes: a request that sends the stored name back, or the same name in other case, is not checked (a name that exists is never refused; the new stored name has the casing asked for), a rename follows the same look-alike and reserved-name rule as create. 409 when the name, the location or the external host and port are taken.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{id}", (string id, HttpContext context) => Delete(definitions, id, context))
                    .RequireScope(Scopes.RegionsWrite)
                    .WithName("deleteRegion")
                    .WithSummary("Deletes the definition (the row only: a running region, its content and the grid's record of it are untouched).")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/{id}/tokens", ([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateRegionTokenRequest body, string id, HttpContext context, ITokenStore store) => CreateToken(definitions, id, body, context, store))
                    .RequireScope(Scopes.TokensAdmin)
                    .WithName("createRegionToken")
                    .WithSummary("Makes the token the region process of this definition holds: scope region:self, good for reading the definitions of the definition's httpPort and nothing else; shown this once. The caller must also hold regions:read (403 scope_not_held). Revoke it with DELETE /v1/tokens/{tokenId}.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);
            });
        }

        // ---- create, update, delete ----

        private static async Task<Results<Created<RegionView>, JsonHttpResult<ApiError>>> Create(MySQLRegionDefinitions definitions, NameGuard names, CreateRegionRequest body, HttpContext context)
        {
            if (body == null)
                return Invalid("Give name, locationX, locationY, internalPort and externalHost (and, if wanted, the other fields).");
            body = body with { Name = RegionDefinitionRules.NormalizeName(body.Name) };
            string problem = Check(body, creating: true);
            if (problem == null && body.Id == Guid.Empty)
                problem = "id must not be the nil UUID.";
            if (problem != null)
                return Invalid(problem);
            if (body.OwnerId == null || body.OwnerId == Guid.Empty)
                return OwnerRequired();

            PrincipalDocument caller = context.Principal();
            Guid id = body.Id ?? Guid.NewGuid();
            (JsonHttpResult<ApiError> unavailable, bool overridden) = await NameRefusal(definitions, names, caller, "region.create", id, body.Name, body.AllowReservedName);
            if (unavailable != null)
                return unavailable;

            RegionDefinition region = new RegionDefinition(
                id, body.Name, body.LocationX.Value, body.LocationY.Value, body.InternalAddress ?? RegionDefinitionRules.DefaultInternalAddress, body.InternalPort.Value, body.ExternalHost,
                body.HttpPort ?? body.InternalPort.Value, body.AllowAlternatePorts ?? false, body.OwnerId.Value, PrimLimitOf(body) ?? 0, body.PhysicalPrimMax ?? 0,
                body.ClampPrimSize ?? false, body.Product ?? 0, body.Access ?? 0, body.OutsideIp ?? String.Empty, body.Enabled ?? true, default, default);

            RegionWrite written = await Task.Run(() => definitions.Create(region));
            if (written.Outcome != RegionOutcome.Done)
            {
                Audit(caller, "region.create", id, "refused: " + Reason(written.Outcome));
                return Taken(written.Outcome);
            }

            Audit(caller, "region.create", id, "created");
            // The override is written when it happened: after the region exists, never for a request that passed the name check and then failed on a location or a port.
            if (overridden)
                Audit(caller, "region.create.override-reserved-name", id, "created although its name matches a reserved pattern; allowed with " + Scopes.NamesOverride);
            return TypedResults.Created("/" + AdminApiServer.Version + "/regions/" + id.ToString("D"), RegionView.Of(written.Region));
        }

        private static async Task<Results<Ok<RegionView>, JsonHttpResult<ApiError>>> Update(MySQLRegionDefinitions definitions, NameGuard names, string id, UpdateRegionRequest body, HttpContext context)
        {
            if (!TryId(id, out Guid regionId))
                return BadId();
            if (body == null)
                return Invalid("Give the fields to change.");
            body = body with { Name = RegionDefinitionRules.NormalizeName(body.Name) };
            string problem = Check(body, creating: false);
            if (problem != null)
                return Invalid(problem);
            if (body.OwnerId == Guid.Empty)
                return OwnerRequired();

            RegionPatch patch = new RegionPatch(body.Name, body.LocationX, body.LocationY, body.InternalAddress, body.InternalPort, body.ExternalHost, body.HttpPort, body.AllowAlternatePorts,
                body.OwnerId, PrimLimitOf(body), body.PhysicalPrimMax, body.ClampPrimSize, body.Product, body.Access, body.OutsideIp, body.Enabled);

            PrincipalDocument caller = context.Principal();
            bool overridden = false;
            if (body.Name != null)
            {
                // ADR 0044 (acceptance): a name that exists is never affected; the rule governs the choosing of a new name. A request that sends the stored name back (a client that re-sends the whole definition) is no choosing,
                // and neither is one that differs from it only by case (owner's decision, 2026-11-22: a look-alike pair that exists can be re-cased). The name written is the one sent, so the casing asked for is stored.
                RegionDefinition stored = await Task.Run(() => definitions.Find(regionId));
                bool unchanged = stored != null && RegionDefinitionRules.IsSameName(stored.Name, body.Name);
                (JsonHttpResult<ApiError> unavailable, bool used) = await NameRefusal(definitions, names, caller, "region.update", regionId, body.Name, body.AllowReservedName, unchanged);
                if (unavailable != null)
                    return unavailable;
                overridden = used;
            }

            RegionWrite written = await Task.Run(() => definitions.Update(regionId, patch));
            switch (written.Outcome)
            {
                case RegionOutcome.Done:
                    Audit(caller, "region.update", regionId, "updated");
                    if (overridden)
                        Audit(caller, "region.update.override-reserved-name", regionId, "updated to a name that matches a reserved pattern; allowed with " + Scopes.NamesOverride);
                    return TypedResults.Ok(RegionView.Of(written.Region));
                case RegionOutcome.NotFound:
                    Audit(caller, "region.update", regionId, "refused: not found");
                    return NotFound();
                default:
                    Audit(caller, "region.update", regionId, "refused: " + Reason(written.Outcome));
                    return Taken(written.Outcome);
            }
        }

        /// <summary>
        /// The look-alike policy of a region's name (handoff brief 62, part B): no refusal when the name may be used, the one refusal otherwise (it names neither the rule, the pattern nor the other region). A name that
        /// matches a reserved pattern is let through when the request asks for the override <b>and</b> the caller holds <c>names:override</c>; asking for it without the scope is refused whatever the name. <c>Overridden</c>
        /// says the override was used: <b>the caller writes its audit line when the write succeeded</b>, so the log never says a reserved name was let through for a request whose write then failed.
        /// <paramref name="unchanged"/> is an update that sends the region's stored name back: nothing is checked (a name that exists is never affected, ADR 0044), but the override flag is still judged.
        /// </summary>
        private static async Task<(JsonHttpResult<ApiError> Refusal, bool Overridden)> NameRefusal(MySQLRegionDefinitions definitions, NameGuard names, PrincipalDocument caller, string op, Guid id, string name, bool? allowReserved, bool unchanged = false)
        {
            if (allowReserved == true && !caller.HasScope(Scopes.NamesOverride))
            {
                m_log.Info(AccessRoutes.AuditLine(caller, op, id, Scopes.NamesOverride, null, "refused: the override of a reserved name needs a scope the caller lacks"));
                return (AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden, "allowReservedName needs the " + Scopes.NamesOverride + " scope, so nothing was changed."), false);
            }

            // The request for the override is judged above whatever the name, so that its answer says nothing about the name; an unchanged name is then simply not checked.
            if (names == null || name == null || unchanged)
                return (null, false);

            NameVerdict verdict = await Task.Run(() => names.CheckSet(NameSet.Region, name, id.ToString("D")));
            bool overridden = false;
            if (verdict == NameVerdict.Reserved && allowReserved == true)
            {
                overridden = true;
                verdict = await Task.Run(() => names.CheckSet(NameSet.Region, name, id.ToString("D"), true));
            }

            // A name that is the same as a definition's under the column's collation keeps the answer the API always gave (name_taken, from the write): the look-alike policy is for what the key cannot see.
            // That holds with the override too: a reserved name that is taken is taken, not unavailable.
            if (verdict == NameVerdict.Lookalike && await Task.Run(() => definitions.NameExists(name, id)))
                return (null, false);

            if (names.Refuses(verdict))
            {
                Audit(caller, op, id, "refused: name unavailable");
                return (AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.NameUnavailable, "That name cannot be used."), false);
            }

            return (null, overridden);
        }

        private static async Task<Results<Ok<RegionDeleteResult>, JsonHttpResult<ApiError>>> Delete(MySQLRegionDefinitions definitions, string id, HttpContext context)
        {
            if (!TryId(id, out Guid regionId))
                return BadId();

            PrincipalDocument caller = context.Principal();
            bool deleted = await Task.Run(() => definitions.Delete(regionId));
            Audit(caller, "region.delete", regionId, deleted ? "deleted" : "refused: not found");
            return deleted ? TypedResults.Ok(new RegionDeleteResult(regionId, true, DeleteNote)) : NotFound();
        }

        // ---- reads ----

        private static async Task<Results<Ok<RegionListResult>, JsonHttpResult<ApiError>>> Search(MySQLRegionDefinitions definitions, string name, int? offset, int? limit)
        {
            int skip = offset ?? 0;
            int take = limit ?? AccessRoutes.DefaultPage;
            if (skip < 0 || skip > MySQLRegionDefinitions.MaxOffset || take < 1 || take > MySQLRegionDefinitions.MaxPage)
                return Invalid("offset must be 0 to " + MySQLRegionDefinitions.MaxOffset + " and limit from 1 to " + MySQLRegionDefinitions.MaxPage + ".");
            if (name != null && (name.Length == 0 || name.Length > RegionDefinitionRules.MaxNameLength || name.Any(char.IsControl)))
                return Invalid("name must be the beginning of a region's name (at most " + RegionDefinitionRules.MaxNameLength + " characters), or left out.");

            // One more than the page, to know whether there is a next one.
            IReadOnlyList<RegionDefinition> rows = await Task.Run(() => definitions.Search(name, skip, take + 1));
            return TypedResults.Ok(new RegionListResult(rows.Take(take).Select(RegionView.Of).ToList(), skip, take, rows.Count > take ? skip + take : null));
        }

        private static async Task<Results<Ok<RegionView>, JsonHttpResult<ApiError>>> Get(MySQLRegionDefinitions definitions, string id)
        {
            if (!TryId(id, out Guid regionId))
                return BadId();

            RegionDefinition region = await Task.Run(() => definitions.Find(regionId));
            return region == null ? NotFound() : TypedResults.Ok(RegionView.Of(region));
        }

        private static async Task<Results<Ok<RegionsOfPortResult>, ContentHttpResult, JsonHttpResult<ApiError>>> ByPort(MySQLRegionDefinitions definitions, string port, string host,
            string format, HttpContext context)
        {
            if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int httpPort) || !RegionDefinitionRules.IsValidPort(httpPort))
                return Invalid("port must be a port number, 1 to 65535.");
            if (host != null && !RegionDefinitionRules.IsValidExternalHost(host))
                return Invalid("host must be an external host name or address, or left out.");
            if (format != null && format != "json" && format != RegionXmlFormat)
                return Invalid("format must be json or " + RegionXmlFormat + ", or left out.");

            // A region:self token reads its own port and no other (decided before anything is read, so it learns nothing about the others). A token that holds
            // regions:read may read any: the route admits either scope, and regions:read is the wider.
            PrincipalDocument caller = context.Principal();
            if (!caller.HasScope(Scopes.RegionsRead))
            {
                // A region token speaks for one process: its port and the external host of the definition it was made for, so a definition of another host on the same port number (or one
                // made later for another host) is not its to read; ?host= can only repeat its own.
                bool own = caller.RegionPort == httpPort && !String.IsNullOrEmpty(caller.RegionHost)
                    && (host == null || String.Equals(host, caller.RegionHost, StringComparison.OrdinalIgnoreCase));
                if (!own)
                {
                    m_log.Info(AccessRoutes.AuditLine(caller, "region.read", null, null, null, "refused: a region token reads only its own port and host"));
                    return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not allow this.");
                }

                host = caller.RegionHost;
            }

            IReadOnlyList<RegionDefinition> rows = await Task.Run(() => definitions.ByHttpPort(httpPort, host));
            if (rows.Count == 0)
                return AuthRoutes.Error(StatusCodes.Status404NotFound, ApiErrors.RegionNotFound, "No region definition is for that port.");

            if (format == RegionXmlFormat)
            {
                // A definition that is stored but cannot be served (no owner, a name the writer cannot hold: written by SQL or an older release) is the caller's to fix: the port's
                // answer is a handled refusal naming its id, never a 500 and never a document with a region missing (a process would start with the wrong set).
                List<RegionDefinition> enabled = rows.Where(r => r.Enabled).ToList();
                foreach (RegionDefinition region in enabled)
                {
                    string why = RegionXml.Problem(region);
                    if (why != null)
                    {
                        m_log.Warn("[ADMIN API]: Region XML for port " + httpPort + " refused: definition " + region.Id.ToString("D") + " cannot be served (" + why + ").");
                        return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.DefinitionInvalid,
                            "The definition " + region.Id.ToString("D") + " of this port cannot be served as region XML: " + why + ". Nothing was served. Fix it with PUT /v1/regions/{id}.");
                    }
                }

                try
                {
                    return TypedResults.Text(RegionXml.Build(enabled), RegionXml.ContentType + "; charset=utf-8");
                }
                catch (Exception e) when (e is ArgumentException || e is System.Xml.XmlException || e is InvalidOperationException)
                {
                    m_log.Warn("[ADMIN API]: Region XML for port " + httpPort + " could not be written (" + e.GetType().Name + "); a stored definition holds a value the XML cannot.");
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.DefinitionInvalid,
                        "A definition of this port holds a value that cannot be written as region XML. Nothing was served. List them with GET /v1/regions/by-port/" + httpPort + " and fix the one that is wrong.");
                }
            }

            return TypedResults.Ok(new RegionsOfPortResult(httpPort, rows.Select(RegionView.Of).ToList()));
        }

        // ---- the region process's token ----

        private static async Task<Results<Created<NewTokenResult>, JsonHttpResult<ApiError>>> CreateToken(MySQLRegionDefinitions definitions, string id, CreateRegionTokenRequest body,
            HttpContext context, ITokenStore store)
        {
            if (!TryId(id, out Guid regionId))
                return BadId();

            PrincipalDocument caller = context.Principal();

            // No escalation: a region token reads one port's definitions, which regions:read already reads, so the maker must hold regions:read.
            if (!caller.HasScope(Scopes.RegionsRead))
                return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiErrors.ScopeNotHeld, "A region token can be made only by a token that holds " + Scopes.RegionsRead + ".");

            RegionDefinition region = await Task.Run(() => definitions.Find(regionId));
            if (region == null)
                return NotFound();

            try
            {
                TimeSpan? lifetime = null;
                if (body?.ExpiresAt != null && body.ExpiresInDays != null)
                    return Invalid("Give expiresAt or expiresInDays, not both.");
                if (body?.ExpiresInDays != null)
                {
                    if (body.ExpiresInDays < 1 || body.ExpiresInDays > (int)NewPrincipal.MaxLifetime.TotalDays)
                        return Invalid("expiresInDays must be 1 to " + (int)NewPrincipal.MaxLifetime.TotalDays + ", or left out for none.");
                    lifetime = TimeSpan.FromDays(body.ExpiresInDays.Value);
                }
                else if (body?.ExpiresAt != null)
                {
                    lifetime = body.ExpiresAt.Value - await store.NowAsync();
                    if (lifetime < TokenRoutes.MinServiceLifetime || lifetime > NewPrincipal.MaxLifetime)
                    {
                        return Invalid("expiresAt must be at least a minute and at most " + (int)NewPrincipal.MaxLifetime.TotalDays + " days from now, or left out for none.");
                    }
                }

                IssuedToken issued = await store.CreateAsync(new NewPrincipal
                {
                    Kind = PrincipalKind.Region,

                    // The maker's id, as a service token carries it: a change to the maker's permissions, or revoking everything of that administrator, ends it too.
                    UserId = caller.UserId,
                    UserName = caller.UserName,
                    Scopes = new[] { Scopes.RegionSelf },
                    Label = "region " + regionId.ToString("D"),
                    Origin = "made by " + caller.UserName + " with token " + caller.TokenId + " for region " + regionId.ToString("D"),
                    RegionPort = region.HttpPort,
                    RegionHost = region.ExternalHost,
                    Lifetime = lifetime,
                });

                // The caller's token was checked before this; if it was revoked since, the new token must not outlive it (as a service token's does not).
                string presented = BearerHandler.BearerValue(context.Request.Headers.Authorization.ToString());
                if (!(await store.ValidateAsync(presented ?? String.Empty)).IsValid)
                {
                    await store.RevokeAsync(issued.Principal.TokenId);
                    return TypedResults.Json(ApiError.ForStatus(StatusCodes.Status401Unauthorized), statusCode: StatusCodes.Status401Unauthorized);
                }

                m_log.Info(AccessRoutes.AuditLine(caller, "region.token", regionId, null, null, "created token " + issued.Principal.TokenId));
                return TypedResults.Created("/" + AdminApiServer.Version + "/tokens/" + issued.Principal.TokenId, NewTokenResult.Of(issued));
            }
            catch (TokenStoreUnavailableException)
            {
                return AuthRoutes.Unavailable();
            }
        }

        // ---- checks and answers ----

        /// <summary>
        /// The region's prim COUNT limit the request asks for, or null when it names none: <c>primLimit</c> when it is given (even 0, which is the default count), else its old
        /// name <c>nonphysicalPrimMax</c>. Both are the one stored number.
        /// </summary>
        internal static int? PrimLimitOf(IRegionFields f)
        {
            return f.PrimLimit ?? f.NonphysicalPrimMax;
        }

        /// <summary>What is wrong with the fields given (a sentence naming the field and what it must be, never the value), or null. A create needs the five required ones.</summary>
        internal static string Check(IRegionFields f, bool creating)
        {
            if (creating)
            {
                if (f.Name == null || f.LocationX == null || f.LocationY == null || f.InternalPort == null || f.ExternalHost == null)
                    return "name, locationX, locationY, internalPort and externalHost are required.";
            }
            else if (f.Name == null && f.LocationX == null && f.LocationY == null && f.InternalAddress == null && f.InternalPort == null && f.ExternalHost == null && f.HttpPort == null
                && f.AllowAlternatePorts == null && f.OwnerId == null && f.NonphysicalPrimMax == null && f.PrimLimit == null && f.PhysicalPrimMax == null && f.ClampPrimSize == null
                && f.Product == null && f.Access == null && f.OutsideIp == null && f.Enabled == null)
            {
                return "Give at least one field to change.";
            }

            if (f.Name != null && !RegionDefinitionRules.IsValidName(f.Name))
                return "name must be " + RegionDefinitionRules.MinNameLength + " to " + RegionDefinitionRules.MaxNameLength + " characters (code points) with no control or invisible character and no space at either end.";
            if ((f.LocationX != null && !RegionDefinitionRules.IsValidCoordinate(f.LocationX.Value)) || (f.LocationY != null && !RegionDefinitionRules.IsValidCoordinate(f.LocationY.Value)))
                return "locationX and locationY must be 0 to " + RegionDefinitionRules.MaxCoordinate + ".";
            if (f.InternalAddress != null && !RegionDefinitionRules.IsValidAddress(f.InternalAddress))
                return "internalAddress must be an IPv4 or IPv6 address.";
            if (f.InternalPort != null && !RegionDefinitionRules.IsValidPort(f.InternalPort.Value))
                return "internalPort must be 1 to 65535.";
            if (f.HttpPort != null && !RegionDefinitionRules.IsValidPort(f.HttpPort.Value))
                return "httpPort must be 1 to 65535.";
            if (f.ExternalHost != null && !RegionDefinitionRules.IsValidExternalHost(f.ExternalHost))
                return "externalHost must be 1 to " + RegionDefinitionRules.MaxExternalHostLength + " characters of letters, digits and . - _ :.";
            if ((f.NonphysicalPrimMax != null && !RegionDefinitionRules.IsValidLimit(f.NonphysicalPrimMax.Value))
                || (f.PrimLimit != null && !RegionDefinitionRules.IsValidLimit(f.PrimLimit.Value))
                || (f.PhysicalPrimMax != null && !RegionDefinitionRules.IsValidLimit(f.PhysicalPrimMax.Value)))
                return "primLimit, nonphysicalPrimMax and physicalPrimMax must be 0 to " + RegionDefinitionRules.MaxLimit + ".";
            if (f.Product != null && !RegionDefinitionRules.IsValidProduct(f.Product.Value))
                return "product must be 0 to " + RegionDefinitionRules.MaxProduct + ".";
            if (f.Access != null && !RegionDefinitionRules.IsValidAccess(f.Access.Value))
                return "access must be 0 or " + RegionDefinitionRules.MaxAccess + ".";
            if (f.OutsideIp != null && !RegionDefinitionRules.IsValidOutsideIp(f.OutsideIp))
                return "outsideIp must be empty, an IPv4 address or a DNS name of at most " + RegionDefinitionRules.MaxOutsideIpLength + " characters (an IPv6 address cannot be used: viewers are sent four bytes).";
            return null;
        }

        private static string Reason(RegionOutcome outcome)
        {
            switch (outcome)
            {
                case RegionOutcome.IdTaken: return "id in use";
                case RegionOutcome.NameTaken: return "name in use";
                case RegionOutcome.LocationTaken: return "location in use";
                case RegionOutcome.EndpointTaken: return "external host and port in use";
                default: return outcome.ToString();
            }
        }

        private static JsonHttpResult<ApiError> Taken(RegionOutcome outcome)
        {
            switch (outcome)
            {
                case RegionOutcome.IdTaken:
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.RegionExists, "A region definition with that id exists already.");
                case RegionOutcome.NameTaken:
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.NameTaken, "A region definition with that name exists already (case and accents do not matter).");
                case RegionOutcome.LocationTaken:
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.LocationTaken, "Another region definition is at that location.");
                default:
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.PortTaken, "Another region definition on that external host uses that internalPort.");
            }
        }

        private static JsonHttpResult<ApiError> OwnerRequired()
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.OwnerRequired,
                "ownerId must be the id of the account that owns the region, and not the nil UUID: a region with no owner would make the simulator look for, or make, an account called Test User.");
        }

        private static bool TryId(string id, out Guid regionId)
        {
            return Guid.TryParseExact(id, "D", out regionId) && regionId != Guid.Empty;
        }

        private static JsonHttpResult<ApiError> BadId()
        {
            return Invalid("id must be a region's UUID.");
        }

        private static JsonHttpResult<ApiError> NotFound()
        {
            return AuthRoutes.Error(StatusCodes.Status404NotFound, ApiErrors.RegionNotFound, "There is no such region definition.");
        }

        private static JsonHttpResult<ApiError> Invalid(string message)
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, message);
        }

        private static void Audit(PrincipalDocument caller, string op, Guid target, string outcome)
        {
            m_log.Info(AccessRoutes.AuditLine(caller, op, target, null, null, outcome));
        }
    }
}
