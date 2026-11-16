using System.Text.Json.Nodes;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>The scaffolding's own comparison: it is of shape, so a value or the order of properties is not a change and a name or a type is.</summary>
    [TestFixture]
    public class GoldenJsonTests
    {
        private static string Shape(string json)
        {
            return GoldenJson.Shape(JsonNode.Parse(json));
        }

        [Test]
        public void ValuesAndTheOrderOfPropertiesAreNotPartOfTheShape()
        {
            Assert.That(Shape("{\"b\":2,\"a\":\"x\",\"c\":[{\"id\":1},{\"id\":2}]}"), Is.EqualTo(Shape("{\"c\":[{\"id\":99}],\"a\":\"another\",\"b\":-1}")));
        }

        [Test]
        public void AnAddedRemovedOrRenamedPropertyIsAChange()
        {
            string golden = Shape("{\"service\":\"x\",\"contract\":1}");

            Assert.That(Shape("{\"service\":\"x\",\"contract\":1,\"extra\":true}"), Is.Not.EqualTo(golden));
            Assert.That(Shape("{\"service\":\"x\"}"), Is.Not.EqualTo(golden));
            Assert.That(Shape("{\"service\":\"x\",\"Contract\":1}"), Is.Not.EqualTo(golden));
        }

        [Test]
        public void ATypeOrANestingChangeIsAChange()
        {
            string golden = Shape("{\"id\":1,\"position\":{\"x\":1.5,\"y\":2,\"z\":3}}");

            Assert.That(Shape("{\"id\":\"1\",\"position\":{\"x\":1.5,\"y\":2,\"z\":3}}"), Is.Not.EqualTo(golden));
            Assert.That(Shape("{\"id\":1,\"position\":[1.5,2,3]}"), Is.Not.EqualTo(golden));
            Assert.That(Shape("{\"id\":1,\"x\":1.5,\"y\":2,\"z\":3}"), Is.Not.EqualTo(golden));
        }
    }
}
