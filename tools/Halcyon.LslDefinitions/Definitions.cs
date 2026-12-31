using System;
using System.Collections.Generic;

namespace Halcyon.LslDefinitions
{
    /// <summary>Where the committed copy of <c>lsl_definitions.yaml</c> comes from: the upstream repository, the commit and its date, the licence (<c>upstream/SOURCE.txt</c>, <c>key: value</c> lines).</summary>
    public sealed class UpstreamSource
    {
        public string Repository { get; private set; }

        public string File { get; private set; }

        public string Commit { get; private set; }

        public string Date { get; private set; }

        public string Licence { get; private set; }

        public static UpstreamSource Parse(string text)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#')
                    continue;
                int colon = line.IndexOf(':');
                if (colon <= 0)
                    throw new FormatException("A line of the source file is not 'key: value': " + line);
                values[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }

            return new UpstreamSource
            {
                Repository = Required(values, "repository"),
                File = Required(values, "file"),
                Commit = Required(values, "commit"),
                Date = Required(values, "date"),
                Licence = Required(values, "licence"),
            };
        }

        private static string Required(Dictionary<string, string> values, string key)
        {
            if (!values.TryGetValue(key, out string value) || value.Length == 0)
                throw new FormatException("The source file has no '" + key + "'.");
            return value;
        }
    }

    /// <summary>One argument of a function or event, in order.</summary>
    public sealed class LslArgument
    {
        public string Name { get; set; }

        public string Type { get; set; }

        /// <summary>The argument's tooltip, or null when the file has none.</summary>
        public string Tooltip { get; set; }
    }

    /// <summary>A library function as the definitions file holds it.</summary>
    public sealed class LslFunction
    {
        public string Name { get; set; }

        public string Return { get; set; }

        /// <summary>The tooltip, or null when the file has none.</summary>
        public string Tooltip { get; set; }

        public List<LslArgument> Arguments { get; } = new List<LslArgument>();

        public bool Deprecated { get; set; }

        public bool Private { get; set; }
    }

    /// <summary>A constant as the definitions file holds it. <see cref="Value"/> is the text the file gives.</summary>
    public sealed class LslConstant
    {
        public string Name { get; set; }

        public string Type { get; set; }

        public string Value { get; set; }

        /// <summary>The tooltip, or null when the file has none.</summary>
        public string Tooltip { get; set; }

        public bool Deprecated { get; set; }

        public bool Private { get; set; }
    }

    /// <summary>An event as the definitions file holds it.</summary>
    public sealed class LslEvent
    {
        public string Name { get; set; }

        /// <summary>The tooltip, or null when the file has none.</summary>
        public string Tooltip { get; set; }

        public List<LslArgument> Arguments { get; } = new List<LslArgument>();

        public bool Deprecated { get; set; }

        public bool Private { get; set; }
    }

    /// <summary>What the definitions file holds, in the file's order.</summary>
    public sealed class LslDefinitionSet
    {
        public List<LslFunction> Functions { get; } = new List<LslFunction>();

        public List<LslConstant> Constants { get; } = new List<LslConstant>();

        public List<LslEvent> Events { get; } = new List<LslEvent>();
    }
}
