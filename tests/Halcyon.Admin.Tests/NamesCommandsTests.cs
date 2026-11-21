using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The commands the look-alike name review added (<c>names status</c>, <c>names orphans</c>, <c>names release</c>) and the line under the conflict report that says how many names of the whole set hold no key.
    /// The table is held to the API's document by <c>CommandTableTests</c>; this is what an operator reads.
    /// </summary>
    [TestFixture]
    public class NamesCommandsTests
    {
        [Test]
        public void TheConflictReportEndsWithTheCountOfTheWholeSetAndTheMoreLine()
        {
            CommandSpec conflicts = CommandTable.All.Single(c => c.Name == "names conflicts");
            JsonNode answer = JsonNode.Parse("{\"set\":\"accounts\",\"conflicts\":[{\"id\":\"a\",\"name\":\"B0b.Smith\",\"kind\":\"lookalike\",\"otherIds\":[\"b\"]}],\"scanned\":200,\"unrecorded\":3,\"next\":\"abc\",\"unrecordedTotal\":250}");
            using StringWriter output = new StringWriter();

            Printer.Table(output, conflicts.View, answer);

            string[] lines = output.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            int total = System.Array.IndexOf(lines, "unrecordedTotal: 250");
            int more = System.Array.FindIndex(lines, l => l.StartsWith("More:", System.StringComparison.Ordinal));
            Assert.That(total, Is.GreaterThanOrEqualTo(0));
            Assert.That(more, Is.GreaterThan(total), "the count comes before the way to the next page");
        }

        [Test]
        public void ALaterPageThatHasNoTotalPrintsNoLineForIt()
        {
            CommandSpec conflicts = CommandTable.All.Single(c => c.Name == "names conflicts");
            JsonNode answer = JsonNode.Parse("{\"set\":\"accounts\",\"conflicts\":[],\"scanned\":10,\"unrecorded\":0,\"next\":null,\"unrecordedTotal\":null}");
            using StringWriter output = new StringWriter();

            Printer.Table(output, conflicts.View, answer);

            Assert.That(output.ToString(), Does.Not.Contain("unrecordedTotal"));
        }

        [Test]
        public void TheNewCommandsAreThereWithTheScopesTheDocsSay()
        {
            Assert.That(CommandTable.All.Single(c => c.Name == "names status").Needs, Is.EqualTo("names:read"));
            Assert.That(CommandTable.All.Single(c => c.Name == "names orphans").Needs, Is.EqualTo("names:read"));
            CommandSpec release = CommandTable.All.Single(c => c.Name == "names release");
            Assert.That(release.Needs, Is.EqualTo("names:write"));
            Assert.That(release.Method, Is.EqualTo("DELETE"));
            Assert.That(release.Params.Select(p => p.Name), Is.EqualTo(new[] { "set", "key" }), "two positional arguments: the set, then the key's id");
        }
    }
}
