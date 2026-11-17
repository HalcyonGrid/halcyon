using System;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace OpenSim.Framework.Communications.Services
{
    /// <summary>
    /// Where a viewer is told to find the grid's pages (handoff brief 39 decision 6). The pages are served by the grid pages process; this resolves,
    /// from one configuration source, the addresses the user server's <c>get_grid_info</c> and each simulator's <c>SimulatorFeatures</c> hand out, so
    /// the two cannot disagree. Stub: filled in by the next commit.
    /// </summary>
    public sealed class GridPagesUrls
    {
        public static GridPagesUrls ForGridInfo(IConfigSource source)
        {
            throw new NotImplementedException();
        }

        public static string DestinationGuide(IConfigSource source, out string note)
        {
            throw new NotImplementedException();
        }

        public static bool TryNormalizePublicUrl(string text, out string url, out string problem)
        {
            throw new NotImplementedException();
        }

        public IReadOnlyDictionary<string, string> Added { get { throw new NotImplementedException(); } }

        public IReadOnlyList<string> Notes { get { throw new NotImplementedException(); } }

        public IReadOnlyList<string> Warnings { get { throw new NotImplementedException(); } }
    }
}
