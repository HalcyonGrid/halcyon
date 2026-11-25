using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Where the archives of the OarCompat checks are. They are real content made by other people and are never part of the repository: the folder is named by the environment
    /// variable <see cref="Variable"/>, and a check skips with a message when the variable, the folder or the file is missing. A check reports counts, element names and asset ids,
    /// never content from an archive.
    /// </summary>
    internal static class OarTestData
    {
        public const string Variable = "HALCYON_TEST_DATA";

        public const string OpenSimArchive = "totalsim.oar";
        public const string HalcyonArchive = "EmptyFlatWeathered.oar";

        /// <summary>The archives the parameterised checks run on: the environment variable HALCYON_OAR_FILES (names separated by commas) or, when it is not set, the five that hold objects.</summary>
        public static System.Collections.Generic.IEnumerable<string> Names()
        {
            string list = Environment.GetEnvironmentVariable("HALCYON_OAR_FILES");
            if (!string.IsNullOrWhiteSpace(list))
                return list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new[] { OpenSimArchive, "MeshBodysGW.oar", "Sandbox2.oar", "Sandbox2r.oar", "sandbox.oar" };
        }

        public static string PathOf(string file)
        {
            string folder = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrWhiteSpace(folder))
                NUnit.Framework.Assert.Ignore(Variable + " is not set: it names the folder that holds the archives these checks read.");
            string path = Path.Combine(folder, file);
            if (!File.Exists(path))
                NUnit.Framework.Assert.Ignore("The archive " + file + " is not in the folder " + Variable + " names.");
            return path;
        }

        /// <summary>One line of a check's report: to the test's output.</summary>
        public static void Say(string line)
        {
            TestContext.Progress.WriteLine(line);
        }
    }
}
