using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The commands of handoff brief 43 stage 3 (archive, terrain, estate): the request each sends, checked against a handler that records it. <c>CommandTableTests</c> holds every one of them to the API's OpenAPI
    /// document and the route table of the docs; what is tested here is what the tool does with an argument: a file is a name and never a path (refused before any request), a number is a number, a destructive
    /// command asks first, and the estate commands send what they were given.
    /// </summary>
    [TestFixture]
    public sealed class Stage3CommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Region = "123e4567-e89b-12d3-a456-426614174000";
        private const string Account = "223e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task ArchiveLoadSendsTheFileTheConfirmationTheSwitchesAndTheListAsTypedAndAsksBeforeAnythingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"dryRun\":true,\"file\":\"plaza.oar\",\"archiveObjects\":12,\"regionObjects\":30}");
            string[] line = { "archive", "load", Region, "--file", "plaza.oar", "--confirm", "load", "--dry-run", "--allow-reassign", "--allowed-id", Account, "--allowed-id", Region };

            CliResult asks = await Cli.Run(Shell(), line, handler: handler);
            Assert.That(asks.Exit, Is.EqualTo(2), "no terminal: a destructive command needs --yes");
            Assert.That(handler.Sent, Is.Empty);

            CliResult dry = await Cli.Run(Shell(), line.Append("--yes").ToArray(), handler: handler);

            Assert.That(dry.Exit, Is.EqualTo(0), dry.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("POST", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/archives:load")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That((json.RootElement.GetProperty("file").GetString(), json.RootElement.GetProperty("confirm").GetString(), json.RootElement.GetProperty("dryRun").GetBoolean(), json.RootElement.GetProperty("allowReassign").GetBoolean()),
                Is.EqualTo(("plaza.oar", "load", true, true)));
            Assert.That(json.RootElement.GetProperty("allowedIds").EnumerateArray().Select(i => i.GetString()), Is.EqualTo(new[] { Account, Region }));
            Assert.That(json.RootElement.TryGetProperty("ignoreErrors", out _), Is.False, "a switch not given is left out");
            Assert.That(dry.Out, Does.Contain("archiveObjects"));
        }

        [TestCase("../escape.oar")]
        [TestCase("..\\escape.oar")]
        [TestCase("dir/file.oar")]
        [TestCase("C:\\x.oar")]
        [TestCase("/etc/passwd")]
        [TestCase(".hidden")]
        [TestCase("a..b")]
        [TestCase("trailing.")]
        [TestCase("with space.oar")]
        [TestCase("line\nbreak.oar")]
        public async Task AFileNameThatIsAPathIsRefusedBeforeAnyRequestIsSentByEveryCommandThatTakesOne(string name)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            foreach (string[] line in new[]
            {
                new[] { "archive", "load", Region, "--file", name, "--confirm", "load", "--yes" },
                new[] { "archive", "save", Region, "--file", name, "--store-assets", "false" },
                new[] { "archive", "scan", Region, "--file", name },
                new[] { "terrain", "load", Region, "--file", name, "--confirm", "load", "--yes" },
                new[] { "terrain", "save", Region, "--file", name },
            })
            {
                CliResult result = await Cli.Run(Shell(), line, handler: handler);
                Assert.That(result.Exit, Is.EqualTo(2), string.Join(" ", line.Take(2)) + ": " + result.Error);
                Assert.That(result.Error, Does.Contain("file"));
            }

            Assert.That(handler.Sent, Is.Empty, "nothing was sent");
        }

        [Test]
        public async Task ArchiveSaveSendsTheSwitchesAndTheListsAndTerrainNumbersGoOutAsNumbers()
        {
            RecordingHandler handler = new RecordingHandler(202, "{\"jobId\":\"0a0a0a0a-1\",\"state\":\"queued\",\"kind\":\"content.archive.save\",\"target\":\"" + Region + "\"}");

            CliResult save = await Cli.Run(Shell(), new[] { "archive", "save", Region, "--file", "plaza.oar", "--store-assets", "true", "--overwrite", "--allowed-creator", Account }, handler: handler);
            Assert.That(save.Exit, Is.EqualTo(0), save.Error);
            using JsonDocument saved = JsonDocument.Parse(handler.Sent[0].Body);
            Assert.That((saved.RootElement.GetProperty("storeAssets").GetBoolean(), saved.RootElement.GetProperty("overwrite").GetBoolean()), Is.EqualTo((true, true)));
            Assert.That(saved.RootElement.GetProperty("allowedCreators").EnumerateArray().Select(c => c.GetString()), Is.EqualTo(new[] { Account }));

            RecordingHandler terrain = new RecordingHandler(200, "{\"operation\":\"elevate\",\"applied\":true}");
            Assert.That((await Cli.Run(Shell(), new[] { "terrain", "elevate", Region, "--amount", "4.5" }, handler: terrain)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "terrain", "multiply", Region, "--factor", "-2" }, handler: terrain)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "terrain", "rescale", Region, "--min", "0", "--max", "100.25" }, handler: terrain)).Exit, Is.EqualTo(0));
            Assert.That(terrain.Sent.Select(s => (s.Uri.Substring(s.Uri.LastIndexOf('/') + 1), s.Body)), Is.EqualTo(new[]
            {
                ("terrain:elevate", "{\"amount\":4.5}"),
                ("terrain:multiply", "{\"factor\":-2}"),
                ("terrain:rescale", "{\"min\":0,\"max\":100.25}"),
            }), "a number is a JSON number");

            foreach (string bad in new[] { "high", "NaN", "Infinity", "1e999", "" })
            {
                CliResult refused = await Cli.Run(Shell(), new[] { "terrain", "fill", Region, "--value", bad, "--confirm", "fill", "--yes" }, handler: terrain);
                Assert.That(refused.Exit, Is.EqualTo(2), bad);
            }

            Assert.That(terrain.Sent.Count, Is.EqualTo(3), "a bad number was refused before a request");
        }

        [Test]
        public async Task TheDestructiveTerrainCommandsAskAndTheTileOptionsGoOutAsIntegers()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"operation\":\"load\",\"applied\":true}");

            foreach (string[] line in new[]
            {
                new[] { "terrain", "fill", Region, "--value", "21", "--confirm", "fill" },
                new[] { "terrain", "revert", Region, "--confirm", "revert" },
                new[] { "terrain", "load", Region, "--file", "t.r32", "--confirm", "load" },
            })
                Assert.That((await Cli.Run(Shell(), line, handler: handler)).Exit, Is.EqualTo(2), string.Join(" ", line.Take(2)) + " asks first");
            Assert.That(handler.Sent, Is.Empty);

            CliResult tile = await Cli.Run(Shell(), new[] { "terrain", "load", Region, "--file", "world.png", "--confirm", "load", "--file-width", "4", "--file-height", "4", "--start-x", "1000", "--start-y", "1001", "--yes" }, handler: handler);
            Assert.That(tile.Exit, Is.EqualTo(0), tile.Error);
            using JsonDocument json = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That((json.RootElement.GetProperty("fileWidth").GetInt32(), json.RootElement.GetProperty("startY").GetInt32()), Is.EqualTo((4, 1001)));
        }

        [Test]
        public async Task TheEstateCommandsSendTheEstateAndWhatTheyWereGiven()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"estateId\":7,\"managers\":[],\"added\":[],\"removed\":[],\"revocation\":\"not_needed\"}");

            Assert.That((await Cli.Run(Shell(), new[] { "estate", "put-region", "7", Region }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "estate", "set-owner", "7", "--owner-id", Account }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "estate", "set-managers", "7", "--manager", Account, "--manager", Region }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "estate", "set-managers", "7", "--manager", "" }, handler: handler)).Exit, Is.EqualTo(0));

            Assert.That(handler.Sent.Select(s => (s.Method, s.Uri.Substring("http://127.0.0.1:9701".Length), s.Body)), Is.EqualTo(new[]
            {
                ("PUT", "/v1/estates/7/regions/" + Region, (string)null),
                ("PUT", "/v1/estates/7/owner", "{\"ownerId\":\"" + Account + "\"}"),
                ("PUT", "/v1/estates/7/managers", "{\"managers\":[\"" + Account + "\",\"" + Region + "\"]}"),
                ("PUT", "/v1/estates/7/managers", "{\"managers\":[]}"),
            }));

            foreach (string bad in new[] { "0", "-1", "7x", "1.5", "99999999999", "../7" })
            {
                CliResult refused = await Cli.Run(Shell(), new[] { "estate", "show", bad }, handler: handler);
                Assert.That(refused.Exit, Is.EqualTo(2), bad);
            }

            Assert.That(handler.Sent.Count, Is.EqualTo(4), "a bad estate id was refused before a request");
        }

        [Test]
        public async Task ArchiveListShowsTheFilesByNameAndSize()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"files\":[{\"name\":\"a.oar\",\"size\":123,\"modified\":\"2026-11-18T10:00:00+00:00\"}],\"truncated\":false}");

            CliResult result = await Cli.Run(Shell(), new[] { "archive", "list" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("a.oar").And.Contain("123"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/process/content"));
        }
    }
}
