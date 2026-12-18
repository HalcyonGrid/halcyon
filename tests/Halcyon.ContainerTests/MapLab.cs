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
        /// <summary>The lab numbers of the regions that are services of the grid: all thirteen, in the order the compose files list them (01 to 06, 09, 0a, 0b, 0c, 0d, then 07 and 08).</summary>
        public static readonly string[] Numbers = { "01", "02", "03", "04", "05", "06", "09", "0a", "0b", "0c", "0d", "07", "08" };

        /// <summary>The block's offline region: <c>up --wait</c> finds it ready like every other service, and <c>deploy/compose/maplab/take-down.sh</c> stops it cleanly afterwards (exit code 0).</summary>
        public const string OfflineService = "region-lab-09";

        /// <summary>The block's crashed region: ready at <c>up --wait</c> too, and killed afterwards by the same step (SIGKILL, exit code 137).</summary>
        public const string CrashedService = "region-lab-0a";

        /// <summary>
        /// The two services the grid tasks take down after the readiness wait. Every test that brings the grid up with <c>up --wait</c> and expects every service healthy runs no such step, so it finds all of them
        /// healthy and needs no exception; only the tests of the step itself (<c>SeededGridTests</c>, <c>MapLabMeasurementTests</c>) look at the two states.
        /// </summary>
        public static readonly string[] TakenDown = { OfflineService, CrashedService };

        /// <summary>The Compose services, <c>region-lab-NN</c>.</summary>
        public static readonly string[] Services = Numbers.Select(n => "region-lab-" + n).ToArray();

        /// <summary>Every region service of the grid: the two test regions and the lab's.</summary>
        public static readonly string[] AllRegionServices = new[] { "region-a", "region-b" }.Concat(Services).ToArray();

        /// <summary>
        /// The region services the developer overlay (<c>compose.dev.yaml</c>) watches: every region but the two taken down, which have no <c>develop.watch</c> (and <c>restart: "no"</c>) so that a build cannot start them again.
        /// A changed simulator output restarts exactly these; <c>MapLabTakeDownTests</c> (Halcyon.DevGrid.Tests) checks this list against the overlay.
        /// </summary>
        public static readonly string[] Watched = AllRegionServices.Except(TakenDown).ToArray();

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
