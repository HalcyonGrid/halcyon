using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Halcyon.StarterOutfit
{
    /// <summary>
    /// <c>Halcyon.StarterOutfit [--parameters FILE] [--bin DIR] [--check]</c>: reads the parameter file (default <c>deploy/starter-outfit/outfit.toml</c>) and writes the default outfit's
    /// wearables, textures, asset set listing and library items below the <c>bin</c> directory (default <c>bin</c>), printing the shape's height. With <c>--check</c> it writes nothing and exits 1 when a
    /// file differs from what a regeneration writes. Run from the repository root by <c>mise run starter-outfit:build</c>. Exit code 0 on success, 2 for a bad command line, 1 for anything else.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            string parameters = Path.Combine("deploy", "starter-outfit", "outfit.toml");
            string bin = "bin";
            bool check = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--check")
                {
                    check = true;
                }
                else if ((args[i] == "--parameters" || args[i] == "--bin") && i + 1 < args.Length)
                {
                    if (args[i] == "--parameters")
                        parameters = args[++i];
                    else
                        bin = args[++i];
                }
                else
                {
                    error.WriteLine("Usage: Halcyon.StarterOutfit [--parameters FILE] [--bin DIR] [--check]");
                    return 2;
                }
            }

            try
            {
                AvatarModel model = AvatarModel.Load();
                OutfitSettings settings = OutfitSettings.Load(parameters, model);
                double height = model.BodyHeight(settings.Parameters["shape"]);
                IReadOnlyList<OutfitFile> files = OutfitBuilder.Build(settings);

                output.WriteLine(parameters + " (revision " + settings.Revision.ToString(CultureInfo.InvariantCulture) + ")");
                output.WriteLine("  shape height: " + height.ToString("0.00", CultureInfo.InvariantCulture) + " m");

                if (check)
                {
                    List<string> different = files.Where(f => !Matches(bin, f)).Select(f => f.Path).ToList();
                    if (different.Count == 0)
                    {
                        output.WriteLine("  " + files.Count + " files, all as a regeneration writes them");
                        return 0;
                    }

                    foreach (string path in different)
                        error.WriteLine("  differs from a regeneration, or is missing: " + path);
                    error.WriteLine("Run: mise run starter-outfit:build, and commit the result.");
                    return 1;
                }

                foreach (OutfitFile file in files)
                {
                    string path = Path.Combine(bin, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, file.Bytes);
                }

                output.WriteLine("  wrote " + files.Count + " files below " + bin);
                return 0;
            }
            catch (Exception e) when (e is OutfitException || e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                error.WriteLine("The starter outfit could not be built: " + e.Message);
                return 1;
            }
        }

        /// <summary>Text must match byte for byte; the textures by their decoded pixels (see <see cref="OutfitCompare"/>).</summary>
        private static bool Matches(string bin, OutfitFile file)
        {
            string path = Path.Combine(bin, file.Path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) && OutfitCompare.Difference(file, File.ReadAllBytes(path)) == null;
        }
    }
}
