using System;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>The parts of the <c>--access-*</c> commands that need no server (ADR 0036 point 7).</summary>
    [TestFixture]
    public class AccessCommandsTests
    {
        [Test]
        public void ARemovalThatFailsPartWayIsStillRevoked()
        {
            // A removal may have deleted some rows before it failed; the tokens are revoked whatever happened.
            int recorded = 0;

            Assert.That(() => AccessCommands.RemoveAndRevoke(() => throw new InvalidOperationException("the database went away half way"), () => recorded++),
                Throws.InvalidOperationException);

            Assert.That(recorded, Is.EqualTo(1));
        }

        [Test]
        public void ARemovalThatSucceedsIsRecordedOnceAndOnlyAfterTheRemoval()
        {
            System.Collections.Generic.List<string> order = new System.Collections.Generic.List<string>();

            AccessCommands.RemoveAndRevoke(() => order.Add("removed"), () => order.Add("recorded"));

            Assert.That(order, Is.EqualTo(new[] { "removed", "recorded" }), "the time is read after the delete, not before");
        }

        [Test]
        public void TheRecordedTimeLeavesASafetyMargin()
        {
            Assert.That(AccessCommands.RevocationMargin, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1)).And.LessThan(TimeSpan.FromSeconds(30)),
                "enough for a store clock a little ahead of this machine's, far below the minute the store accepts");
        }
    }
}
