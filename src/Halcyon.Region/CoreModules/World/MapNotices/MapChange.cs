// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// What a region tells a map service has changed: the six names of the service's <c>changes</c> array (docs/map-change-notices.md). A set of them is one pending notice.
    /// The order of the values is the order the names are written in.
    /// </summary>
    [Flags]
    public enum MapChange
    {
        None = 0,
        RegionStart = 1,
        RegionStop = 2,
        TerrainElevation = 4,
        TerrainTexture = 8,
        Prim = 16,
        Environment = 32,
    }

    public static class MapChanges
    {
        private static readonly MapChange[] s_all =
        {
            MapChange.RegionStart, MapChange.RegionStop, MapChange.TerrainElevation, MapChange.TerrainTexture, MapChange.Prim, MapChange.Environment,
        };

        /// <summary>The changes in a set, one value each, in the order of the enum.</summary>
        public static IEnumerable<MapChange> Each(MapChange set)
        {
            foreach (MapChange change in s_all)
            {
                if ((set & change) != 0)
                    yield return change;
            }
        }

        /// <summary>The names of the changes in a set, in the order of the enum, spelled as the service reads them (case-sensitive: an unknown name is a 400).</summary>
        public static IEnumerable<string> Names(MapChange set)
        {
            foreach (MapChange change in Each(set))
                yield return NameOf(change);
        }

        /// <summary>The service's name for one change. A fixed table, not <c>ToString</c>: the spelling is the service's contract.</summary>
        public static string NameOf(MapChange change)
        {
            switch (change)
            {
                case MapChange.RegionStart: return "RegionStart";
                case MapChange.RegionStop: return "RegionStop";
                case MapChange.TerrainElevation: return "TerrainElevation";
                case MapChange.TerrainTexture: return "TerrainTexture";
                case MapChange.Prim: return "Prim";
                case MapChange.Environment: return "Environment";
                default: throw new ArgumentOutOfRangeException(nameof(change), "one change at a time");
            }
        }
    }
}
