using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost;

namespace Halcyon.GridPages
{
    /// <summary>The grid pages process on <see cref="ServiceProgram"/>. Stub: the next commit.</summary>
    public static class GridPagesService
    {
        public const int Contract = 1;

        public static readonly ServiceDefinition<GridPagesSettings> Definition = CreateDefinition(null);

        internal static ServiceDefinition<GridPagesSettings> CreateDefinition(
            Func<GridPagesSettings, (Func<CancellationToken, Task<IReadOnlyList<string>>> Regions, Func<CancellationToken, Task<CoreCounts>> Counts)> core)
        {
            return new ServiceDefinition<GridPagesSettings>(
                GridPagesSettings.SectionName, "GRID PAGES", "gridpages.toml", GridPagesSettings.FromConfig, (builder, settings) => { })
            {
                SecretKeys = new[] { "core_connection_string" },
            };
        }
    }
}
