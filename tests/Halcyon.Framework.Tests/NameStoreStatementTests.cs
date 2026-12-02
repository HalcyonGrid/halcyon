using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Names;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The part of <see cref="MySQLNameStore"/> that is a decision and not SQL (handoff brief 62, part B review): the keys of one name are written in one canonical order whatever order they were given in, so two
    /// statements over the same rows cannot lock them against each other. The statements themselves, and concurrent claims, are <c>NameStoreTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public class NameStoreStatementTests
    {
        [Test]
        public void TheKeysOfOneNameAreWrittenInTheOrderOfTheirHashWhateverOrderTheyAreGivenIn()
        {
            string[] keys = { "alpha", "bravo", "charlie", "delta" };
            string[] reversed = keys.Reverse().ToArray();

            Dictionary<string, object> forward = MySQLNameStore.KeyParameters(NameSet.Account, keys, "owner", out string forwardMarkers, true);
            Dictionary<string, object> backward = MySQLNameStore.KeyParameters(NameSet.Account, reversed, "owner", out string backwardMarkers, true);

            string[] written = Enumerable.Range(0, keys.Length).Select(i => (string)forward["?h" + i]).ToArray();
            Assert.That(written, Is.Ordered.Using<string>(StringComparer.Ordinal), "ascending by hash");
            Assert.That(written.OrderBy(h => h, StringComparer.Ordinal), Is.EqualTo(keys.Select(MySQLNameStore.HashOf).OrderBy(h => h, StringComparer.Ordinal)), "and they are the hashes of the keys");
            Assert.That(backwardMarkers, Is.EqualTo(forwardMarkers));
            Assert.That(Enumerable.Range(0, keys.Length).Select(i => (string)backward["?h" + i]), Is.EqualTo(written), "the same sequence for the same keys in the other order");
        }

        [Test]
        public void AKeyGivenTwiceIsWrittenOnce()
        {
            Dictionary<string, object> parms = MySQLNameStore.KeyParameters(NameSet.Group, new[] { "same", "same" }, null, out string markers, false);

            Assert.That(parms.Keys.Count(k => k.StartsWith("?h", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(markers, Is.EqualTo("?h0"));
        }
    }
}
