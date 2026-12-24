using System.Collections.Generic;

namespace Halcyon.LslDefinitions
{
    /// <summary>One file the generator writes: its path relative to the repository root and its text.</summary>
    public sealed class GeneratedFile
    {
        public GeneratedFile(string path, string text)
        {
            Path = path;
            Text = text;
        }

        public string Path { get; }

        public string Text { get; }
    }

    /// <summary>Every output the generator makes from one reading of the definitions file. A new output is one more entry here (and one more comparison in the tests).</summary>
    public static class Generator
    {
        public const string NameFixturePath = "tests/Fixtures/lsl-second-life-names.tsv";

        public static IReadOnlyList<GeneratedFile> Outputs(LslDefinitionSet set, UpstreamSource source)
        {
            return new[]
            {
                new GeneratedFile(NameFixturePath, NameFixtureWriter.Render(set, source)),
                new GeneratedFile(SecondLifeTextWriter.Path, SecondLifeTextWriter.Render(set, source)),
            };
        }
    }
}
