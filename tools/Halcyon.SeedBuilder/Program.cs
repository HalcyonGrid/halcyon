using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// <c>Halcyon.SeedBuilder [--content DIR] [--output DIR] [--previous-neighbours]</c>: writes <c>region-a.oar</c>, <c>region-b.oar</c> and <c>manifest.json</c> (what is in them, for the tests that check a running grid against it), and the map lab's <c>lab-NN.oar</c> archives and <c>maplab-manifest.json</c>, to
    /// the output directory (default <c>artifacts/seed</c>), from the scripts and notecards in the content directory (default <c>deploy/compose/seed</c>). Run from the repository root by
    /// <c>mise run seed:build</c>. With <c>--previous-neighbours</c> it also writes <c>region-west.oar</c>, <c>region-north.oar</c> and <c>region-south.oar</c> (the ground beside region A, for the crossing harness's earlier neighbours; not part of the seed world of a grid). Exit code 0 on success, 2 for a bad command line, 1 for anything else.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            string content = Path.Combine("deploy", "compose", "seed");
            string output = Path.Combine("artifacts", "seed");
            bool neighbours = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--previous-neighbours")
                {
                    neighbours = true;
                }
                else if ((args[i] == "--content" || args[i] == "--output") && i + 1 < args.Length)
                {
                    if (args[i] == "--content")
                        content = args[++i];
                    else
                        output = args[++i];
                }
                else
                {
                    Console.Error.WriteLine("Usage: Halcyon.SeedBuilder [--content DIR] [--output DIR] [--previous-neighbours]");
                    return 2;
                }
            }

            try
            {
                Run(content, output);
                if (neighbours)
                    WritePreviousNeighbours(content, output);
                return 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                Console.Error.WriteLine("The seed world could not be built: " + e.Message);
                return 1;
            }
        }

        /// <summary>Writes the ground of the three regions beside region A that the crossing harness gives to earlier releases (not in the manifest: they are not part of the seed world).</summary>
        public static void WritePreviousNeighbours(string contentDirectory, string outputDirectory)
        {
            foreach (BuiltRegion region in SeedWorld.BuildPreviousNeighbours(new ContentFiles(contentDirectory)))
            {
                OarWriter.Write(Path.Combine(outputDirectory, region.ArchiveName), region);
                Console.WriteLine(region.ArchiveName + ": " + region.Name + ", the ground only");
            }
        }

        /// <summary>Builds the world and writes the archives and the manifest.</summary>
        public static void Run(string contentDirectory, string outputDirectory)
        {
            BuiltRegion[] regions = SeedWorld.Build(new ContentFiles(contentDirectory));
            List<object> manifest = new List<object>();

            foreach (BuiltRegion region in regions)
            {
                OarWriter.Write(Path.Combine(outputDirectory, region.ArchiveName), region);
                manifest.Add(new { name = region.Name, archive = region.ArchiveName, objects = region.Objects.Count, prims = region.PrimCount, assets = region.Assets.Count, walkField = WalkField.Manifest(region), contentsTest = ContentsTest.Manifest(region), crossingBridge = CrossingBridge.Manifest(region), ridePlatform = RidePlatform.Manifest(region), captured = Captured.Manifest(region.Captured), terrainPatchSamples = region.TerrainPatchSamples });
                Console.WriteLine(region.ArchiveName + ": " + region.Name + ", " + region.Objects.Count + " objects (" + region.PrimCount + " prims), " + region.Assets.Count + " assets");
            }

            File.WriteAllText(Path.Combine(outputDirectory, "manifest.json"), JsonSerializer.Serialize(new { owner = SeedIds.TestAccount.ToString(), regions = manifest }, new JsonSerializerOptions { WriteIndented = true }) + "\n");

            // The map lab (handoff brief 107): an archive for each of its regions and its own manifest, beside the seed world's.
            LabBuilt[] lab = LabBuild.Build(new ContentFiles(contentDirectory));
            foreach (LabBuilt region in lab)
            {
                OarWriter.Write(Path.Combine(outputDirectory, region.Archive.ArchiveName), region.Archive);
                Console.WriteLine(region.Archive.ArchiveName + ": " + region.Region.Name + ", " + region.Archive.Objects.Count + " objects (" + region.Archive.PrimCount + " prims), " + region.Archive.Assets.Count + " assets");
            }
            foreach (int number in LabLand.Numbers)
                File.WriteAllText(Path.Combine(outputDirectory, LabWorld.ByNumber(number).LandFileName), LabLand.FileText(number));
            LabManifest.Write(Path.Combine(outputDirectory, LabWorld.ManifestName), lab);
        }
    }
}
