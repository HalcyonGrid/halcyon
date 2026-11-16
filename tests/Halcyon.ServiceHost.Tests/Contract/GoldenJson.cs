using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using NUnitAssert = NUnit.Framework.Assert;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// A wire format pinned by a committed example. <c>GoldenJson.Assert(actual, "status")</c> compares the <b>shape</b> of a reply
    /// (the property names, the kind of each value and the nesting; not the values, not the order of properties, and for an array the
    /// shape of its first element) with <c>Contract/status.json</c> beside the calling test file. A service's wire format is a
    /// contract from its first release (ADR 0029 point 5): a change is deliberate, so the test fails with a sentence that says so.
    /// </summary>
    public static class GoldenJson
    {
        public const string UpdateVariable = "HALCYON_UPDATE_CONTRACT";

        public static void Assert(string actualJson, string name, [CallerFilePath] string callerFile = null)
        {
            string path = Path.Combine(Path.GetDirectoryName(callerFile), "Contract", name + ".json");

            if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonSerializer.Serialize(JsonNode.Parse(actualJson), new JsonSerializerOptions { WriteIndented = true }) + "\n");
                NUnitAssert.Inconclusive("Rewrote " + path + "; commit it with the change and say in the commit message that the wire format changed on purpose.");
            }

            NUnitAssert.That(File.Exists(path), Is.True, "The golden file " + path + " does not exist. Create it with " + UpdateVariable + "=1.");

            string expected = Shape(JsonNode.Parse(File.ReadAllText(path)));
            string actual = Shape(JsonNode.Parse(actualJson));
            NUnitAssert.That(actual, Is.EqualTo(expected),
                "the wire format changed: if that is deliberate set " + UpdateVariable + "=1 and say so in the commit.\nGolden file: " + path);
        }

        /// <summary>The shape of a JSON value as text: properties sorted, values replaced by their kind.</summary>
        public static string Shape(JsonNode node)
        {
            switch (node)
            {
                case null:
                    return "null";

                case JsonObject obj:
                    return "{" + String.Join(",", obj.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => "\"" + p.Key + "\":" + Shape(p.Value))) + "}";

                case JsonArray array:
                    return array.Count == 0 ? "[]" : "[" + Shape(array[0]) + "]";

                default:
                    switch (node.GetValueKind())
                    {
                        case JsonValueKind.String: return "string";
                        case JsonValueKind.Number: return "number";
                        case JsonValueKind.True:
                        case JsonValueKind.False: return "boolean";
                        default: return "null";
                    }
            }
        }
    }
}
