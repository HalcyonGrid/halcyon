using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>The two numbers read from the core database: how many regions are registered, how many agents are marked online.</summary>
    public sealed record CoreCounts(long RegisteredRegions, long OnlineAgents);

    public sealed record ServiceStatus(string Name, string Status);

    public sealed record RegionCount(long Registered);

    public sealed record AgentCount(long Online);

    /// <summary>The status answer, as <c>GET /gridpages/v1/status</c> writes it. Stub: the next commit.</summary>
    public sealed record StatusReply(int Version, string Status, string Message, IReadOnlyList<ServiceStatus> Services, RegionCount Regions, AgentCount Agents, string CheckedAt);

    public sealed class StatusService : IDisposable
    {
        public StatusService(GridPagesSettings settings, PageStore pages, TimeProvider time, Func<CancellationToken, Task<CoreCounts>> counts)
        {
        }

        public Task<StatusReply> GetAsync(CancellationToken cancellation)
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
        }
    }
}
