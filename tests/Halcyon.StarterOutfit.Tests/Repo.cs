using System.IO;
using System.Runtime.CompilerServices;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>Where the repository's files are: the tests read the shipped parameter file and the checked-in generated files.</summary>
    internal static class Repo
    {
        private static string Root([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", ".."));
        }

        public static string FromRoot(params string[] parts)
        {
            return Path.Combine(Root(), Path.Combine(parts));
        }

        public static string ParameterFile => FromRoot("deploy", "starter-outfit", "outfit.toml");

        public static string Bin => FromRoot("bin");

        public static string ParameterText => File.ReadAllText(ParameterFile);
    }
}
