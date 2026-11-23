using System.Diagnostics;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The alias table's local ids: forgetting a circuit's locals is cheap, so a hostile capture cannot make a reduction take minutes.</summary>
    [TestFixture]
    public class AliasTableTests
    {
        [Test]
        public void Forgetting_the_locals_of_a_circuit_takes_time_that_does_not_grow_with_the_other_circuits_locals()
        {
            // The reviewer's input: 100000 locals on circuit 2 and 20000 AgentMovementComplete packets on circuit 1 took 9.2 s with a scan of every local per forget (about eight minutes at the limits).
            AliasTable table = new AliasTable(1_000_000);
            for (uint i = 0; i < 100_000; i++)
                table.LocalAlias(2, i);

            Stopwatch watch = Stopwatch.StartNew();
            for (int i = 0; i < 20_000; i++)
                table.ForgetLocals(1);
            watch.Stop();

            Assert.That(watch.Elapsed.TotalMilliseconds, Is.LessThan(1000), "forgetting must not scan the table");
        }

        [Test]
        public void Forgetting_a_circuits_locals_gives_its_ids_new_aliases_and_leaves_other_circuits_alone()
        {
            AliasTable table = new AliasTable(100);
            AliasRef onTwo = table.LocalAlias(2, 7);
            AliasRef onOne = table.LocalAlias(1, 7);
            Assert.That(table.LocalAlias(2, 7), Is.SameAs(onTwo));

            table.ForgetLocals(2);

            Assert.That(table.LocalAlias(2, 7), Is.Not.SameAs(onTwo), "a region reuses its local ids: the same number is a new object");
            Assert.That(table.LocalAlias(2, 7), Is.SameAs(table.LocalAlias(2, 7)));
            Assert.That(table.LocalAlias(1, 7), Is.SameAs(onOne));

            AliasRef again = table.LocalAlias(1, 9);
            table.ForgetLocal(1, 9);
            Assert.That(table.LocalAlias(1, 9), Is.Not.SameAs(again));
        }
    }
}
