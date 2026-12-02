using System;
using System.Collections.Generic;
using Halcyon.Data.MySQL;

namespace Halcyon.AdminApi.Regions
{
    /// <summary>The fields of a region definition a client may give (create, and update): all optional here, the route says which a create needs.</summary>
    public interface IRegionFields
    {
        string Name { get; }
        uint? LocationX { get; }
        uint? LocationY { get; }
        string InternalAddress { get; }
        int? InternalPort { get; }
        string ExternalHost { get; }
        int? HttpPort { get; }
        bool? AllowAlternatePorts { get; }
        Guid? OwnerId { get; }
        /// <summary>The old name of <see cref="PrimLimit"/> (the region's prim COUNT limit, in spite of the name); <see cref="PrimLimit"/> wins when both are given.</summary>
        int? NonphysicalPrimMax { get; }
        /// <summary>The region's prim COUNT limit; 0 is the default, 45000.</summary>
        int? PrimLimit { get; }
        int? PhysicalPrimMax { get; }
        bool? ClampPrimSize { get; }
        int? Product { get; }
        int? Access { get; }
        string OutsideIp { get; }
        bool? Enabled { get; }
    }

    /// <summary>
    /// The body of <c>POST /v1/regions</c>. <c>name</c>, <c>locationX</c>, <c>locationY</c>, <c>internalPort</c> and <c>externalHost</c> are required; <c>httpPort</c> is the port of
    /// the region process's HTTP listener and defaults to <c>internalPort</c> (the one number most grids use for both); <c>id</c>, when given, is the region's UUID (an existing region
    /// keeps the id its stored objects are filed under). <b><c>ownerId</c> is required</b> (<c>400 owner_required</c>) and never the nil UUID: a region with no owner would make the
    /// simulator look for, or make, an account called Test User. There is no estate and no status: <c>enabled</c> is what a status would have been.
    /// </summary>
    public sealed record CreateRegionRequest(
        Guid? Id,
        string Name,
        uint? LocationX,
        uint? LocationY,
        string InternalAddress,
        int? InternalPort,
        string ExternalHost,
        int? HttpPort,
        bool? AllowAlternatePorts,
        Guid? OwnerId,
        int? NonphysicalPrimMax,
        int? PrimLimit,
        int? PhysicalPrimMax,
        bool? ClampPrimSize,
        int? Product,
        int? Access,
        string OutsideIp,
        bool? Enabled,
        bool? AllowReservedName = null) : IRegionFields;

    /// <summary>The body of <c>PUT /v1/regions/{id}</c>: the fields to change; those left out keep their value. The id cannot change.</summary>
    public sealed record UpdateRegionRequest(
        string Name,
        uint? LocationX,
        uint? LocationY,
        string InternalAddress,
        int? InternalPort,
        string ExternalHost,
        int? HttpPort,
        bool? AllowAlternatePorts,
        Guid? OwnerId,
        int? NonphysicalPrimMax,
        int? PrimLimit,
        int? PhysicalPrimMax,
        bool? ClampPrimSize,
        int? Product,
        int? Access,
        string OutsideIp,
        bool? Enabled,
        bool? AllowReservedName = null) : IRegionFields;

    /// <summary>The body of <c>POST /v1/regions/{id}/tokens</c> (optional): when the token ends, as a time or as a number of days from now, 1 to 3650 (not both; none of them: when revoked).</summary>
    public sealed record CreateRegionTokenRequest(DateTimeOffset? ExpiresAt, int? ExpiresInDays);

    /// <summary>A region definition as the API shows it. <c>primLimit</c> is the region's prim COUNT limit; <c>nonphysicalPrimMax</c> is the same number under its old name, kept for clients written against it.</summary>
    public sealed record RegionView(
        Guid Id,
        string Name,
        uint LocationX,
        uint LocationY,
        string InternalAddress,
        int InternalPort,
        string ExternalHost,
        int HttpPort,
        bool AllowAlternatePorts,
        Guid OwnerId,
        int NonphysicalPrimMax,
        int PrimLimit,
        int PhysicalPrimMax,
        bool ClampPrimSize,
        int Product,
        int Access,
        string OutsideIp,
        bool Enabled,
        DateTimeOffset Created,
        DateTimeOffset Updated)
    {
        public static RegionView Of(RegionDefinition region)
        {
            return new RegionView(region.Id, region.Name, region.LocationX, region.LocationY, region.InternalAddress, region.InternalPort, region.ExternalHost, region.HttpPort,
                region.AllowAlternatePorts, region.OwnerId, region.PrimLimit, region.PrimLimit, region.PhysicalPrimMax, region.ClampPrimSize, region.Product, region.Access,
                region.OutsideIp, region.Enabled, Utc(region.CreatedUtc), Utc(region.UpdatedUtc));
        }

        private static DateTimeOffset Utc(DateTime time)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc));
        }
    }

    /// <summary>One page of <c>GET /v1/regions</c>, by name. <see cref="Next"/> is the next offset, or null at the end.</summary>
    public sealed record RegionListResult(IReadOnlyList<RegionView> Regions, int Offset, int Limit, int? Next);

    /// <summary>The answer of <c>GET /v1/regions/by-port/{port}</c>: every definition of the process whose HTTP listener is on that port, disabled ones included (<c>enabled</c> says which).</summary>
    public sealed record RegionsOfPortResult(int Port, IReadOnlyList<RegionView> Regions);

    /// <summary>The answer of <c>DELETE /v1/regions/{id}</c>.</summary>
    public sealed record RegionDeleteResult(Guid Id, bool Deleted, string Note);
}
