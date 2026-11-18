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
    /// route, parameters, body properties or answer fields the API no longer has. (Brief 43 adds route families and extends this test with them.)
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
            Assert.That(commands.Except(routes), Is.Empty, "commands for routes the API does not have (brief 43's commands arrive with their routes)");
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
                case ParamType.Boolean:
                    Assert.That(types, Does.Contain("boolean"), where);
                    break;
                case ParamType.Guid:
                    Assert.That(format, Is.EqualTo("uuid"), where);
                    break;
                case ParamType.DateTime:
                    Assert.That(format, Is.EqualTo("date-time"), where);
                    break;
                case ParamType.ScopeList:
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

                JsonProperty success = operation.GetProperty("responses").EnumerateObject().First(r => r.Name.StartsWith("2", StringComparison.Ordinal));
                JsonElement answer = Schema(schemas, success.Value.GetProperty("content").GetProperty("application/json").GetProperty("schema"));
                JsonElement properties = answer.GetProperty("properties");

                if (command.View.Path != null)
                {
                    Assert.That(properties.TryGetProperty(command.View.Path, out JsonElement nested), Is.True, command.Name + " shows " + command.View.Path);
                    properties = Schema(schemas, nested).GetProperty("properties");
                }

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
