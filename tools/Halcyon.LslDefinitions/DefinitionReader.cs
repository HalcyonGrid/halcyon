using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.RepresentationModel;

namespace Halcyon.LslDefinitions
{
    /// <summary>
    /// Reads <c>lsl_definitions.yaml</c> as data (YamlDotNet's representation model: nothing is constructed from a tag, so no code can be run by the file). Only the three sections the generator uses are read:
    /// <c>functions</c>, <c>constants</c> and <c>events</c>; the SLua fields and everything else are ignored.
    /// </summary>
    public static class DefinitionReader
    {
        public static LslDefinitionSet Parse(string yaml)
        {
            YamlStream stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1 || !(stream.Documents[0].RootNode is YamlMappingNode root))
                throw new FormatException("The definitions file is not one YAML mapping.");

            LslDefinitionSet set = new LslDefinitionSet();
            foreach (KeyValuePair<string, YamlMappingNode> entry in Section(root, "functions"))
            {
                LslFunction f = new LslFunction
                {
                    Name = entry.Key,
                    Return = Text(entry.Value, "return") ?? throw new FormatException("Function " + entry.Key + " has no return type."),
                    Tooltip = Tooltip(entry.Value),
                    Deprecated = Flag(entry.Value, "deprecated"),
                    Private = Flag(entry.Value, "private"),
                };
                ReadArguments(entry.Key, entry.Value, f.Arguments);
                set.Functions.Add(f);
            }

            foreach (KeyValuePair<string, YamlMappingNode> entry in Section(root, "constants"))
            {
                set.Constants.Add(new LslConstant
                {
                    Name = entry.Key,
                    Type = Text(entry.Value, "type") ?? throw new FormatException("Constant " + entry.Key + " has no type."),
                    Value = Text(entry.Value, "value"),
                    Tooltip = Tooltip(entry.Value),
                    Deprecated = Flag(entry.Value, "deprecated"),
                    Private = Flag(entry.Value, "private"),
                });
            }

            foreach (KeyValuePair<string, YamlMappingNode> entry in Section(root, "events"))
            {
                LslEvent e = new LslEvent { Name = entry.Key, Tooltip = Tooltip(entry.Value), Deprecated = Flag(entry.Value, "deprecated"), Private = Flag(entry.Value, "private") };
                ReadArguments(entry.Key, entry.Value, e.Arguments);
                set.Events.Add(e);
            }

            return set;
        }

        private static IEnumerable<KeyValuePair<string, YamlMappingNode>> Section(YamlMappingNode root, string name)
        {
            if (!root.Children.TryGetValue(new YamlScalarNode(name), out YamlNode node) || !(node is YamlMappingNode section))
                throw new FormatException("The definitions file has no '" + name + "' section.");
            foreach (KeyValuePair<YamlNode, YamlNode> child in section.Children)
            {
                if (!(child.Key is YamlScalarNode key) || !(child.Value is YamlMappingNode body))
                    throw new FormatException("An entry of '" + name + "' is not a name with a mapping.");
                yield return new KeyValuePair<string, YamlMappingNode>(key.Value, body);
            }
        }

        private static void ReadArguments(string owner, YamlMappingNode body, List<LslArgument> into)
        {
            if (!body.Children.TryGetValue(new YamlScalarNode("arguments"), out YamlNode node))
                return;
            if (!(node is YamlSequenceNode list))
                throw new FormatException(owner + ": arguments is not a list.");
            foreach (YamlNode item in list.Children)
            {
                // each argument is a one-entry mapping: name to { type, tooltip, ... }
                if (!(item is YamlMappingNode one) || one.Children.Count != 1)
                    throw new FormatException(owner + ": an argument is not a one-entry mapping.");
                foreach (KeyValuePair<YamlNode, YamlNode> arg in one.Children)
                {
                    YamlScalarNode argName = arg.Key as YamlScalarNode ?? throw new FormatException(owner + ": an argument's name is not text.");
                    YamlMappingNode argBody = arg.Value as YamlMappingNode ?? throw new FormatException(owner + ": an argument has no body.");
                    into.Add(new LslArgument
                    {
                        Name = argName.Value,
                        Type = Text(argBody, "type") ?? throw new FormatException(owner + ": argument " + argName.Value + " has no type."),
                        Tooltip = Tooltip(argBody),
                    });
                }
            }
        }

        private static string Text(YamlMappingNode body, string key)
        {
            if (body.Children.TryGetValue(new YamlScalarNode(key), out YamlNode node) && node is YamlScalarNode scalar)
                return scalar.Value;
            return null;
        }

        // A tooltip as YAML gives it (a plain scalar folded onto one line, a block keeping its line breaks) with the ends trimmed; an empty one is none.
        private static string Tooltip(YamlMappingNode body)
        {
            string text = Text(body, "tooltip")?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }

        // `deprecated` is either true or a mapping naming what replaces it; `private` is true. Absent or false is not set.
        private static bool Flag(YamlMappingNode body, string key)
        {
            if (!body.Children.TryGetValue(new YamlScalarNode(key), out YamlNode node))
                return false;
            return !(node is YamlScalarNode scalar) || !(string.IsNullOrEmpty(scalar.Value) || string.Equals(scalar.Value, "false", StringComparison.Ordinal));
        }
    }
}
