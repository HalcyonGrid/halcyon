using System;
using System.Collections;
using System.Collections.Generic;

namespace Halcyon.Configuration
{
    /// <summary>
    /// Environment variables as configuration: <c>HALCYON__&lt;SECTION&gt;__&lt;KEY&gt;=value</c> sets <c>[Section] key</c>
    /// (ADR 0016 decision 4). Both names ignore case, so <c>HALCYON__STARTUP__GRIDMODE=true</c> overrides <c>[Startup] gridmode</c>.
    /// This is the way to supply a secret or a container setting without a file. A section or key whose name contains
    /// <c>__</c>, or that is empty, cannot be addressed this way. Variables are read once, when the source is made.
    /// </summary>
    public sealed class EnvironmentConfigSource : ConfigSource
    {
        public const string Prefix = "HALCYON__";

        /// <summary>The variable that sets the key, whatever its case in the environment.</summary>
        public static string VariableName(string section, string key)
        {
            return Prefix + section.ToUpperInvariant() + "__" + key.ToUpperInvariant();
        }

        public EnvironmentConfigSource() : this(Environment.GetEnvironmentVariables())
        {
        }

        public EnvironmentConfigSource(IDictionary variables)
        {
            // Sorted, so that two variables naming the same key (different case on a case-sensitive system) always resolve the same way.
            List<string> names = new List<string>();
            foreach (object name in variables.Keys)
            {
                string text = name as string;
                if (text != null && text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                    names.Add(text);
            }
            names.Sort(StringComparer.Ordinal);

            foreach (string name in names)
            {
                string rest = name.Substring(Prefix.Length);
                int split = rest.IndexOf("__", StringComparison.Ordinal);
                if (split <= 0 || split + 2 >= rest.Length || rest.IndexOf("__", split + 2, StringComparison.Ordinal) >= 0)
                    continue;

                string value = variables[name] as string;
                if (value == null)
                    continue;

                GetOrAddSection(rest.Substring(0, split)).SetText(rest.Substring(split + 2), value);
            }
        }

        /// <summary>The names of the variables that were used, for the start-up log. Never their values.</summary>
        public static IEnumerable<string> NamesIn(IDictionary variables)
        {
            foreach (object name in variables.Keys)
            {
                string text = name as string;
                if (text != null && text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                    yield return text;
            }
        }
    }
}
