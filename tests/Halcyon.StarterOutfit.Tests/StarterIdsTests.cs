using System;
using Halcyon.StarterOutfit;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    [TestFixture]
    public class StarterIdsTests
    {
        /// <summary>The name-based UUID RFC 4122 style tools agree on: Python's uuid.uuid5(uuid.NAMESPACE_DNS, "www.example.com").</summary>
        [Test]
        public void Version5IsTheStandardNameBasedUuid()
        {
            Assert.That(StarterIds.Version5("6ba7b810-9dad-11d1-80b4-00c04fd430c8", "www.example.com"), Is.EqualTo("2ed6657d-e927-568b-95e1-2665a8aea6a2"));
            Assert.That(StarterIds.Version5("6ba7b810-9dad-11d1-80b4-00c04fd430c8", "python.org"), Is.EqualTo("886313e1-3b8a-5372-9b90-0c9aee199e5d"));
        }

        [Test]
        public void TheNamespaceIsAVersion4Uuid()
        {
            Guid ns = Guid.Parse(StarterIds.Namespace);
            Assert.That(ns.Version, Is.EqualTo(4));
        }

        [Test]
        public void TheSameNameGivesTheSameIdentifierAndDifferentNamesDifferentOnes()
        {
            Assert.That(StarterIds.Asset(1, "shape"), Is.EqualTo(StarterIds.Asset(1, "shape")));
            Assert.That(StarterIds.Asset(1, "shape"), Is.Not.EqualTo(StarterIds.Asset(1, "skin")));
            Assert.That(StarterIds.Asset(1, "shape"), Is.Not.EqualTo(StarterIds.Item("shape")), "an item and its asset are different things");
        }

        [Test]
        public void AnAssetIdentifierFollowsTheRevisionAndAnItemIdentifierDoesNot()
        {
            Assert.That(StarterIds.Asset(2, "shape"), Is.Not.EqualTo(StarterIds.Asset(1, "shape")));
            Assert.That(StarterIds.Item("shape"), Is.EqualTo(StarterIds.Item("shape")));
        }

        [Test]
        public void TheIdentifiersAreFixedForTheShippedRevision()
        {
            // A change here changes every library and asset id of the outfit (and the library ids test): do it on purpose.
            Assert.That(StarterIds.Asset(1, "shape"), Is.EqualTo(StarterIds.Version5(StarterIds.Namespace, "asset:r1:shape")));
            Assert.That(StarterIds.Item("shape"), Is.EqualTo(StarterIds.Version5(StarterIds.Namespace, "item:shape")));
        }
    }
}
