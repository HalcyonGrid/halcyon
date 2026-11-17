using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>The names of the pages: a fixed allow-list. A request never names a file.</summary>
    public static class PageNames
    {
        public const string Splash = "splash";
        public const string Terms = "terms";
        public const string About = "about";
        public const string Help = "help";
        public const string Destinations = "destinations";
        public const string StatusMessage = "status-message";

        public static readonly IReadOnlyList<string> All = new[] { Splash, Terms, About, Help, Destinations, StatusMessage };
    }

    /// <summary>One page as served: its body, a short hash of the body, where it came from and when the file last changed.</summary>
    public sealed record PageContent(string Name, string Body, string Version, DateTimeOffset? UpdatedAt, string Source, bool IsBuiltInLayout);

    /// <summary>The pages of the grid. Stub: the next commit.</summary>
    public sealed class PageStore
    {
        public PageStore(GridPagesSettings settings, TimeProvider time, Func<CancellationToken, Task<IReadOnlyList<string>>> registeredRegions)
        {
        }

        public Task<PageContent> GetAsync(string name, CancellationToken cancellation)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyList<PageContent>> ListAsync(CancellationToken cancellation)
        {
            throw new NotImplementedException();
        }

        /// <summary>At start-up: one warning when the content folder has no <c>terms.html</c>.</summary>
        public void CheckContentFolder()
        {
            throw new NotImplementedException();
        }
    }
}
