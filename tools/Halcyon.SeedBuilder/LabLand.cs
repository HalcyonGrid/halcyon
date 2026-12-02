using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Halcyon.Data;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.SeedBuilder
{
    /// <summary>One parcel of a lab land file.</summary>
    public sealed record LabParcel(UUID Id, string Name, UUID Owner, bool GroupOwned, int[][] Rectangles, OSDMap Environment);

    /// <summary>
    /// The land files of the map lab (handoff brief 107, stage 2b), read by <c>[Startup] seed_land</c> (the format is in <c>docs/environment.md</c>). An archive carries no parcels, so the parcels, their environments, the switch
    /// "parcels may override" and the layer scripts put on an environment are here.
    /// <para><b>07 and 08</b> (the same parcels): a north-west quadrant with Night's cycle, a north-east with Fog's (deeded to the test group), a south-west with Dusk's, a south-east with none of its own, in it a 5 by 5 cell parcel with none
    /// (an override-only parcel cannot exist: a parcel with no environment of its own has no day to layer an override on, so this one shows the region's, which is what the brief asked of it) and, along the north edge of the quadrant, a
    /// stripe one cell wide with a murky-water environment; and, along the south edge, a strip of 130 one-cell parcels (the 64 cells of the first two rows and two of the third), each with a tiny environment of its own. Region 07 has
    /// the switch on and the default region environment; 08 the switch off and region 05's fog as its own. <b>06</b>: one parcel over the region (its UUID and owner fixed) and, as the layer scripts put on the region's environment, a red water fog.</para>
    /// </summary>
    public static class LabLand
    {
        /// <summary>The regions that have a land file.</summary>
        public static readonly int[] Numbers = { 6, 7, 8 };

        /// <summary>The cells of the strip of one-cell parcels.</summary>
        public const int StripParcels = 130;

        public static bool Has(int number) { return Numbers.Contains(number); }

        /// <summary>The switch the file sets: on in 07, off in 08, not touched in 06.</summary>
        public static bool? Switch(int number) { return number == 7 ? true : number == 8 ? false : (bool?)null; }

        /// <summary>The red water fog of region 06 as the rule list a file holds it: the colour, the density and the underwater modifier.</summary>
        public static readonly (string Rule, double[][] Args) RedWaterFog = ("WATER_FOG", new[] { new[] { 0.85, 0.10, 0.10 }, new[] { 3.0 }, new[] { 1.0 } });

        private static UUID Id(int number, string name) { return SeedIds.Named("parcel/" + number.ToString("x2") + "/" + name); }

        public static IReadOnlyList<LabParcel> Parcels(int number)
        {
            UUID account = SeedIds.TestAccount;
            UUID group = TestGridData.GroupId(account);
            if (number == 6)
                return new[] { new LabParcel(Id(6, "whole"), "Map Lab Dusk", account, false, new[] { new[] { 0, 0, 63, 63 } }, null) };

            List<LabParcel> parcels = new List<LabParcel>
            {
                new LabParcel(Id(number, "NW"), "Map Lab NW", account, false, new[] { new[] { 0, 32, 31, 63 } }, LabEnvironments.DayCycle(4)),
                new LabParcel(Id(number, "NE"), "Map Lab NE", group, true, new[] { new[] { 32, 32, 63, 63 } }, LabEnvironments.DayCycle(5)),
                // The south-west quadrant without the strip (rows 0 and 1, and the first two cells of row 2).
                new LabParcel(Id(number, "SW"), "Map Lab SW", account, false, new[] { new[] { 0, 3, 31, 31 }, new[] { 2, 2, 31, 2 } }, LabEnvironments.DayCycle(6)),
                // The south-east quadrant without the strip, the 5 by 5 parcel and the stripe.
                new LabParcel(Id(number, "SE"), "Map Lab SE", account, false, new[] { new[] { 32, 2, 63, 11 }, new[] { 32, 12, 43, 16 }, new[] { 49, 12, 63, 16 }, new[] { 32, 17, 63, 30 } }, null),
                new LabParcel(Id(number, "SE-5x5"), "Map Lab SE script-override parcel", account, false, new[] { new[] { 44, 12, 48, 16 } }, null),
                new LabParcel(Id(number, "SE-stripe"), "Map Lab SE murky stripe", account, false, new[] { new[] { 32, 31, 63, 31 } }, LabEnvironments.MurkyStripe()),
            };

            for (int i = 0; i < StripParcels; i++)
            {
                int x = i % 64, y = i / 64;
                parcels.Add(new LabParcel(Id(number, "strip-" + i), "Map Lab strip " + (i + 1), account, false, new[] { new[] { x, y, x, y } }, LabEnvironments.Tiny(i + 1)));
            }
            return parcels;
        }

        private static JsonArray Rules((string Rule, double[][] Args) rule)
        {
            JsonArray args = new JsonArray();
            foreach (double[] a in rule.Args)
                args.Add(a.Length == 1 ? (JsonNode)JsonValue.Create(a[0]) : new JsonArray(a.Select(d => (JsonNode)JsonValue.Create(d)).ToArray()));
            return new JsonArray(new JsonObject { ["rule"] = rule.Rule, ["args"] = args });
        }

        /// <summary>The text of the land file of region <paramref name="number"/>, or null for a region with none.</summary>
        public static string FileText(int number)
        {
            if (!Has(number))
                return null;

            JsonObject file = new JsonObject { ["version"] = 1 };
            if (Switch(number).HasValue)
                file["allowParcelEnvironment"] = Switch(number).Value;
            if (number == 6)
                file["regionScriptOverrides"] = Rules(RedWaterFog);

            JsonArray parcels = new JsonArray();
            foreach (LabParcel p in Parcels(number))
            {
                JsonObject parcel = new JsonObject
                {
                    ["id"] = p.Id.ToString(),
                    ["name"] = p.Name,
                    ["description"] = "A parcel of the map lab (deploy/compose/maplab/README.md).",
                    ["ownerId"] = p.Owner.ToString(),
                    ["groupOwned"] = p.GroupOwned,
                    ["cells"] = new JsonArray(p.Rectangles.Select(r => (JsonNode)new JsonArray(r.Select(n => (JsonNode)JsonValue.Create(n)).ToArray())).ToArray()),
                };
                if (p.Environment != null)
                    parcel["environment"] = LabEnvironments.Xml(p.Environment);
                parcels.Add(parcel);
            }
            file["parcels"] = parcels;
            return file.ToJsonString(new JsonSerializerOptions { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        }

        /// <summary>A summary for the manifest: the file, the switch and the parcels, as facts.</summary>
        public static object Summary(int number)
        {
            if (!Has(number))
                return null;
            IReadOnlyList<LabParcel> parcels = Parcels(number);
            return new
            {
                file = LabWorld.ByNumber(number).LandFileName,
                allowParcelEnvironment = Switch(number),
                regionScriptOverride = number == 6 ? "water fog, red (0.85, 0.10, 0.10), density 3, underwater modifier 1" : null,
                parcelCount = parcels.Count,
                parcels = parcels.Select(p => new
                {
                    id = p.Id.ToString(),
                    name = p.Name,
                    ownerId = p.Owner.ToString(),
                    groupOwned = p.GroupOwned,
                    cellCount = p.Rectangles.Sum(r => (r[2] - r[0] + 1) * (r[3] - r[1] + 1)),
                    rectangles = p.Rectangles,
                    environment = p.Environment == null ? "none of its own" : p.Environment["name"].AsString(),
                }).ToArray(),
            };
        }
    }
}
