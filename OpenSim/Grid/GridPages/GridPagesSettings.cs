using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.ServiceHost;

namespace Halcyon.GridPages
{
    /// <summary>One service the status page polls: a short name and the address of its <c>/health/ready</c>.</summary>
    public sealed record StatusServiceEntry(string Name, string HealthUrl);

    /// <summary>What <c>gridpages.toml</c> says. Stub: the next commit reads the keys.</summary>
    public sealed class GridPagesSettings : ServiceSettings
    {
        public const string SectionName = "GridPages";

        public const int DefaultPort = 8009;

        public GridPagesSettings() : base(SectionName, DefaultPort)
        {
        }

        public string PublicUrl { get; set; } = String.Empty;

        public string GridName { get; set; } = String.Empty;

        public string Contact { get; set; } = String.Empty;

        public string LoginUrl { get; set; } = String.Empty;

        public string ContentDir { get; set; } = String.Empty;

        public int CacheSeconds { get; set; } = 10;

        public int StatusCacheSeconds { get; set; } = 10;

        public bool ShowCounts { get; set; } = true;

        public string CoreConnectionString { get; set; } = String.Empty;

        public IReadOnlyList<StatusServiceEntry> StatusServices { get; set; } = Array.Empty<StatusServiceEntry>();

        public IReadOnlyList<string> StatusServiceProblems { get; set; } = Array.Empty<string>();

        public static GridPagesSettings FromConfig(IConfigSource source)
        {
            GridPagesSettings settings = new GridPagesSettings();
            settings.ReadFrom(source);
            return settings;
        }
    }
}
