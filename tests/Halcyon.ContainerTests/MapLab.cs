using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The map lab's region services on the Compose test grid (handoff brief 107, <c>deploy/compose/maplab/README.md</c>): ordinary regions of the grid, one process each, so every test that lists the grid's services lists them.
    /// Their number, name, UUID, cell and counts are in <c>artifacts/seed/maplab-manifest.json</c>, which the seed build writes.
    /// </summary>
    internal static class MapLab
    {
        /// <summary>The lab numbers of the regions that are services of the grid: all eleven, in the order the compose files list them (01 to 06, 09, 0a, 0b, then 07 and 08).</summary>
        public static readonly string[] Numbers = { "01", "02", "03", "04", "05", "06", "09", "0a", "0b", "07", "08" };

        /// <summary>The Compose services, <c>region-lab-NN</c>.</summary>
        public static readonly string[] Services = Numbers.Select(n => "region-lab-" + n).ToArray();

        /// <summary>Every region service of the grid: the two test regions and the lab's.</summary>
        public static readonly string[] AllRegionServices = new[] { "region-a", "region-b" }.Concat(Services).ToArray();

        /// <summary>The variable that moves the host side of a lab region's published port (<c>HALCYON_REGION_LAB_01_PORT</c>), for the tests that run beside a grid someone has up.</summary>
        public static string PortVariable(string number)
        {
            return "HALCYON_REGION_LAB_" + number.ToUpperInvariant() + "_PORT";
        }

        /// <summary>The lab's published port variables, each with a port from <paramref name="first"/> on, one for each region.</summary>
        public static IEnumerable<KeyValuePair<string, string>> MovedPorts(int first)
        {
            int next = first;
            foreach (string number in Numbers)
                yield return new KeyValuePair<string, string>(PortVariable(number), (next++).ToString());
        }
    }
}
