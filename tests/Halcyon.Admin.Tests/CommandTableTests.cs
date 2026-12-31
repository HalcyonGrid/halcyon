using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The command table held to the API it is a client of, so that the two cannot drift: the OpenAPI document of a process serving every group, built here in process
    /// (the user server's groups and the bridge's), and the route table of docs/admin-api.md. A route added without a command fails here, and so does a command whose
    /// route, parameters, body properties or answer fields the API does not have.
    /// </summary>
    [TestFixture]
    public sealed class CommandTableTests
    {
        private static JsonDocument s_document;

        [OneTimeSetUp]
        public async Task Fetch()
        {
            s_document = await RealApi.OpenApiOfEverything();
        }

        [OneTimeTearDown]
        public void Dispose()
        {
            s_document?.Dispose();
        }

        private static IEnumerable<(string Method, string Path, JsonElement Operation)> Operations()
        {
            foreach (JsonProperty path in s_document.RootElement.GetProperty("paths").EnumerateObject())
                foreach (JsonProperty method in path.Value.EnumerateObject())
                    yield return (method.Name.ToUpperInvariant(), path.Name, method.Value);
        }

        private static string Key(string method, string path) => method + " " + path;

        [Test]
        public void EveryRouteOfTheApiIsACommandOrIsListedWithTheReasonItHasNone()
        {
            string[] routes = Operations().Select(o => Key(o.Method, o.Path)).ToArray();
            string[] commands = CommandTable.All.Select(c => Key(c.Method, c.Route)).ToArray();

            Assert.That(commands, Is.Unique, "two commands for one route");
            Assert.That(routes.Except(commands).Except(CommandTable.NoCommand.Keys), Is.Empty, "routes of the API with no command: add one to CommandTable.All (or a reason to CommandTable.NoCommand)");
            Assert.That(commands.Except(routes), Is.Empty, "commands for routes the API does not have");
            Assert.That(CommandTable.NoCommand.Keys.Except(routes), Is.Empty, "a NoCommand entry for a route that is gone: delete it");
            Assert.That(CommandTable.NoCommand.Keys.Intersect(commands), Is.Empty, "a route is a command or has none");
            foreach (string reason in CommandTable.NoCommand.Values)
                Assert.That(reason, Is.Not.Empty);
        }

        [Test]
        public void ThePathAndQueryParametersAreTheApis()
        {
            foreach ((string method, string path, JsonElement operation) in Operations())
            {
                CommandSpec command = CommandTable.All.SingleOrDefault(c => c.Method == method && c.Route == path);
                if (command == null)
                    continue;

                (string Name, string In)[] api = operation.TryGetProperty("parameters", out JsonElement parameters)
                    ? parameters.EnumerateArray().Select(p => (p.GetProperty("name").GetString(), p.GetProperty("in").GetString())).ToArray()
                    : Array.Empty<(string, string)>();

                Assert.That(command.Params.Where(p => p.In == ParamIn.Path).Select(p => p.Name), Is.EquivalentTo(api.Where(p => p.In == "path").Select(p => p.Name)), command.Name + " path");
                foreach (ParamSpec p in command.Params.Where(p => p.In == ParamIn.Path))
                    Assert.That(path, Does.Contain("{" + p.Name + "}"), command.Name);

                // Every query parameter the API takes has an option, and the other way round; the one the tool sends for --xml is the API's format.
                string[] queries = command.Params.Where(p => p.In == ParamIn.Query).Select(p => p.Name).Concat(command.CanBeXml ? new[] { "format" } : Array.Empty<string>()).ToArray();
                Assert.That(queries, Is.EquivalentTo(api.Where(p => p.In == "query").Select(p => p.Name)), command.Name + " query");
            }
        }

        [Test]
        public void TheBodyPropertiesAreTheRequestModelsOfTheApiWithTheTypesTheyTake()
        {
            JsonElement schemas = s_document.RootElement.GetProperty("components").GetProperty("schemas");
            foreach ((string method, string path, JsonElement operation) in Operations())
            {
                CommandSpec command = CommandTable.All.SingleOrDefault(c => c.Method == method && c.Route == path);
                if (command == null)
                    continue;

                ParamSpec[] body = command.Params.Where(p => p.In == ParamIn.Body).ToArray();
                if (!operation.TryGetProperty("requestBody", out JsonElement requestBody))
                {
                    Assert.That(body, Is.Empty, command.Name + " sends a body the route does not take");
                    continue;
                }

                string reference = requestBody.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
                JsonElement properties = schemas.GetProperty(reference.Substring(reference.LastIndexOf('/') + 1)).GetProperty("properties");
                Assert.That(body.Select(p => p.Name), Is.EquivalentTo(properties.EnumerateObject().Select(p => p.Name)), command.Name + ": the request model and the command's body must list the same properties");

                foreach (ParamSpec param in body)
                    AssertType(command, param, properties.GetProperty(param.Name));
            }
        }

        private static void AssertType(CommandSpec command, ParamSpec param, JsonElement schema)
        {
            string[] types = schema.TryGetProperty("type", out JsonElement type)
                ? (type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).ToArray() : new[] { type.GetString() })
                : Array.Empty<string>();
            string format = schema.TryGetProperty("format", out JsonElement f) ? f.GetString() : null;
            string where = command.Name + " --" + param.OptionName;

            switch (param.Type)
            {
                case ParamType.Integer:
                    Assert.That(types, Does.Contain("integer"), where);
                    break;
                case ParamType.Number:
                    Assert.That(types, Does.Contain("number"), where);
                    break;
                case ParamType.Boolean:
                case ParamType.OnOff:
                case ParamType.Switch:
                    Assert.That(types, Does.Contain("boolean"), where);
                    break;
                case ParamType.Vector:
                    // A request model of its own (three numbers): a reference to it, or the object itself.
                    Assert.That(types.Length == 0 || types.Contains("object"), Is.True, where);
                    break;
                case ParamType.Guid:
                    Assert.That(format, Is.EqualTo("uuid"), where);
                    break;
                case ParamType.DateTime:
                    Assert.That(format, Is.EqualTo("date-time"), where);
                    break;
                case ParamType.ScopeList:
                case ParamType.StringList:
                    Assert.That(types, Does.Contain("array"), where);
                    break;
                default:
                    Assert.That(types, Does.Contain("string"), where);
                    break;
            }
        }

        [Test]
        public void EveryFieldATableShowsIsInTheAnswerTheApiDescribes()
        {
            JsonElement schemas = s_document.RootElement.GetProperty("components").GetProperty("schemas");
            foreach ((string method, string path, JsonElement operation) in Operations())
            {
                CommandSpec command = CommandTable.All.SingleOrDefault(c => c.Method == method && c.Route == path);
                if (command == null)
                    continue;

                // Every success the route can answer with (a stop is 200 or 202 with a job): a column may be in any of them, and the table shows what is present.
                List<JsonElement> answers = operation.GetProperty("responses").EnumerateObject().Where(r => r.Name.StartsWith("2", StringComparison.Ordinal))
                    .Select(r => Schema(schemas, r.Value.GetProperty("content").EnumerateObject().First().Value.GetProperty("schema"))).ToList();
                Assert.That(answers, Is.Not.Empty, command.Name);
                JsonElement answer = answers[0];
                JsonElement properties = answer.GetProperty("properties");
                if (answers.Count > 1)
                {
                    Assert.That(command.View.Path, Is.Null, command.Name);
                    Assert.That(command.View.List, Is.Null, command.Name);
                    foreach (string column in command.View.Columns)
                        Assert.That(answers.Any(a => a.GetProperty("properties").TryGetProperty(column, out _)), Is.True, command.Name + " shows " + column + ", which no answer of the route has");
                    continue;
                }

                if (command.View.Path != null)
                {
                    Assert.That(properties.TryGetProperty(command.View.Path, out JsonElement nested), Is.True, command.Name + " shows " + command.View.Path);
                    properties = Schema(schemas, nested).GetProperty("properties");
                }

                JsonElement answerProperties = properties;
                foreach (string footer in command.View.Footer)
                    Assert.That(answerProperties.TryGetProperty(footer, out _), Is.True, command.Name + " prints " + footer + " after its rows, which the answer does not have");

                if (command.View.List != null)
                {
                    Assert.That(properties.TryGetProperty(command.View.List, out JsonElement list), Is.True, command.Name + " lists " + command.View.List);
                    if (command.Params.Any(p => p.Name == "offset"))
                        Assert.That(properties.TryGetProperty("next", out _), Is.True, command.Name + ": a paged list answers with the next offset");
                    properties = Schema(schemas, list.GetProperty("items")).GetProperty("properties");
                }

                foreach (string column in command.View.Columns)
                    Assert.That(properties.TryGetProperty(column, out _), Is.True, command.Name + " shows " + column + ", which the answer does not have");
            }
        }

        private static JsonElement Schema(JsonElement schemas, JsonElement schema)
        {
            if (schema.TryGetProperty("$ref", out JsonElement reference))
            {
                string name = reference.GetString();
                return schemas.GetProperty(name.Substring(name.LastIndexOf('/') + 1));
            }
            return schema;
        }

        /// <summary>What a command's help says it needs is what docs/admin-api.md says the route needs; the docs are held to the code by the admin API's own tests.</summary>
        [Test]
        public void WhatACommandNeedsIsWhatTheRouteTableOfTheDocsSays()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));
            Dictionary<string, string> needs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match row in Regex.Matches(docs, @"^\| `(?<m>GET|POST|PUT|DELETE) (?<p>/v1/[^`\s\[?]+)[^`]*`.*?\| (?<needs>[^|]+?) \| ", RegexOptions.Multiline))
                needs[Key(row.Groups["m"].Value, row.Groups["p"].Value)] = row.Groups["needs"].Value.Replace("`", string.Empty);

            // Health and capabilities are described under the table and need nothing.
            int checkedRoutes = 0;
            foreach (CommandSpec command in CommandTable.All)
            {
                string key = Key(command.Method, command.Route);
                if (command.Verb == "health" || command.Verb == "capabilities")
                {
                    Assert.That(command.Needs, Is.EqualTo("nothing"), command.Name);
                    continue;
                }

                Assert.That(needs.TryGetValue(key, out string documented), Is.True, key + " is not in the route table of docs/admin-api.md");
                Assert.That(command.Needs, Is.EqualTo(documented), key);
                checkedRoutes++;
            }

            Assert.That(checkedRoutes, Is.GreaterThan(30));
        }

        [Test]
        public void EveryScopeACommandNeedsIsOneThatTokenCreateCanBeGivenOrALoginHolds()
        {
            // A scope named in the table is a scope of docs/admin-api.md's scope table: a typo in a Needs string would fail the test above, and this pins the names.
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));
            IEnumerable<string> scopes = CommandTable.All.SelectMany(c => c.Needs.Split(" or ")).Where(n => n != "nothing" && n != "a token").Distinct();
            foreach (string scope in scopes)
                Assert.That(docs, Does.Contain("`" + scope + "`"), scope);
        }

        [Test]
        public void EveryCommandIsInAGroupOrIsTopLevelAndHasASummary()
        {
            Assert.That(CommandTable.All.Select(c => c.Name), Is.Unique);
            foreach (CommandSpec command in CommandTable.All)
            {
                Assert.That(command.Summary, Is.Not.Empty, command.Name);
                Assert.That(command.View, Is.Not.Null, command.Name);
                if (command.Group != null)
                    Assert.That(CommandTable.Groups.Select(g => g.Name), Does.Contain(command.Group), command.Name);
                foreach (ParamSpec param in command.Params)
                    Assert.That(param.Help, Is.Not.Empty, command.Name + " " + param.Name);
            }
            Assert.That(CommandTable.Groups.Select(g => g.Name), Is.EquivalentTo(CommandTable.All.Where(c => c.Group != null).Select(c => c.Group).Distinct()));
        }

        [Test]
        public void NoCommandReadsAPasswordFromAnOptionValue()
        {
            foreach (CommandSpec command in CommandTable.All)
            {
                IReadOnlyDictionary<string, bool> options = CommandLineParser.OptionsOf(command);
                Assert.That(options.Keys.Where(k => k.Contains("password", StringComparison.Ordinal) && !k.EndsWith("-env", StringComparison.Ordinal) && !k.EndsWith("-file", StringComparison.Ordinal)), Is.Empty, command.Name);
                Assert.That(command.Params.Where(p => p.Type != ParamType.Secret && p.Name.Contains("assword", StringComparison.Ordinal)), Is.Empty, command.Name);
            }
        }

        /// <summary>
        /// The drift test reads the document of <see cref="RealApi.Everything"/>, a hand-written list of the route groups. This guard holds that list to the code: every place under
        /// src/ that builds a route group is found by a scan, and its name must be one <c>Everything()</c> serves and the API's own list of group names, so a group added to the
        /// API fails here until it is in the list, and so in the document, and so has commands (or a reason in <c>NoCommand</c>).
        /// </summary>
        [Test]
        public void EveryRouteGroupTheApiCodeBuildsIsOneTheDriftTestSees()
        {
            string src = Path.Combine(RepositoryRoot(), "src");
            List<string> literal = new List<string>();
            int sites = 0;
            foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    continue;
                string text = File.ReadAllText(file);
                sites += Regex.Matches(text, @"new\s+AdminApiRouteGroup\s*\(").Count;
                literal.AddRange(Regex.Matches(text, @"new\s+AdminApiRouteGroup\s*\(\s*""(?<name>[a-z-]+)""").Select(m => m.Groups["name"].Value));
            }

            Assert.That(sites, Is.EqualTo(literal.Count), "a route group is built with a name that is not a literal: the scan cannot see it; use a literal");
            Assert.That(literal, Is.Unique, "a group name is built twice");

            string[] served = RealApi.Everything().Select(g => g.Name).ToArray();
            Assert.That(served, Is.Unique);
            Assert.That(literal, Is.EquivalentTo(served), "RealApi.Everything() must serve every route group the code builds (and none it does not)");
            Assert.That(Halcyon.AdminApi.AdminApiRouteGroup.Names, Is.EquivalentTo(served), "AdminApiRouteGroup.Names and the groups served differ");

            // And the commands: every group served has a command for each of its routes (the test above), so a group with no route at all would be invisible there.
            Assert.That(served, Is.Not.Empty);
        }

        /// <summary>
        /// What the OpenAPI document says is required, and the values it lists as the only ones allowed, against what the command line demands. The generator marks every property of
        /// a request model required (it does not know the API's rule), so the document can only prove the necessary half: what the command line demands, the API must too.
        /// </summary>
        [Test]
        public void WhatTheCommandsRequireAndTheValuesTheyOfferAreWhatTheDocumentAllows()
        {
            JsonElement schemas = s_document.RootElement.GetProperty("components").GetProperty("schemas");
            foreach ((string method, string path, JsonElement operation) in Operations())
            {
                CommandSpec command = CommandTable.All.SingleOrDefault(c => c.Method == method && c.Route == path);
                if (command == null)
                    continue;

                if (operation.TryGetProperty("parameters", out JsonElement parameters))
                {
                    foreach (JsonElement parameter in parameters.EnumerateArray())
                    {
                        string name = parameter.GetProperty("name").GetString();
                        bool required = parameter.TryGetProperty("required", out JsonElement r) && r.GetBoolean();
                        ParamSpec spec = command.Params.SingleOrDefault(p => p.Name == name && p.In == (parameter.GetProperty("in").GetString() == "path" ? ParamIn.Path : ParamIn.Query));
                        if (spec == null)
                            continue; // the query parameter the tool sends for --xml
                        if (required)
                            Assert.That(spec.Required, Is.True, command.Name + " " + name + ": the API requires it, so does the command line");
                        if (parameter.GetProperty("schema").TryGetProperty("enum", out JsonElement values))
                            Assert.That(spec.Choices, Is.EquivalentTo(values.EnumerateArray().Select(v => v.GetString())), command.Name + " " + name);
                        else
                            Assert.That(spec.Choices, Is.Null.Or.Empty, command.Name + " " + name + " offers values the API does not list");
                    }
                }

                if (operation.TryGetProperty("requestBody", out JsonElement requestBody))
                {
                    string reference = requestBody.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
                    JsonElement schema = schemas.GetProperty(reference.Substring(reference.LastIndexOf('/') + 1));
                    HashSet<string> required = schema.TryGetProperty("required", out JsonElement list) ? list.EnumerateArray().Select(v => v.GetString()).ToHashSet() : new HashSet<string>();
                    foreach (ParamSpec param in command.Params.Where(p => p.In == ParamIn.Body && p.Required))
                        Assert.That(required, Does.Contain(param.Name), command.Name + " --" + param.OptionName + " is required by the command line and not by the API's request model");
                    foreach (JsonProperty property in schema.GetProperty("properties").EnumerateObject())
                    {
                        ParamSpec param = command.Params.Single(p => p.In == ParamIn.Body && p.Name == property.Name);
                        if (property.Value.TryGetProperty("enum", out JsonElement values))
                            Assert.That(param.Choices, Is.EquivalentTo(values.EnumerateArray().Select(v => v.GetString())), command.Name + " " + property.Name);
                        else
                            Assert.That(param.Choices, Is.Null.Or.Empty, command.Name + " " + property.Name + " offers values the API does not list");
                    }
                }
            }
        }

        private static string RepositoryRoot()
        {
            string directory = TestContext.CurrentContext.TestDirectory;
            while (directory != null && !File.Exists(Path.Combine(directory, "Halcyon.slnx")))
                directory = Path.GetDirectoryName(directory);
            Assert.That(directory, Is.Not.Null, "the repository root");
            return directory;
        }
    }
}
