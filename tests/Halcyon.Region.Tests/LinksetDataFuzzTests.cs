using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The property and mutation test of ADR scripting/0003's alternatives section: the reader is given random buffers and bit-flipped valid ones, from every source alike (it has one entry), and
    /// either accepts them or fails with the one defined failure. It never throws, never allocates more than the buffer's length and the offset array, and an accepted buffer re-encodes
    /// to the same bytes (so the writer and the reader agree on one canonical form).
    /// </summary>
    [TestFixture]
    public class LinksetDataFuzzTests
    {
        private static LinksetData RandomStore(Random rng, int pairs)
        {
            LinksetData d = new LinksetData();
            for (int i = 0; i < pairs; i++)
            {
                string name = RandomText(rng, 1, 12);
                string value = RandomText(rng, 1, 40);
                if (rng.Next(5) == 0)
                    d.WriteProtected(name, value, RandomText(rng, 1, 8), out _);
                else
                    d.Write(name, value, out _);
            }
            return d;
        }

        private static string RandomText(Random rng, int min, int max)
        {
            StringBuilder sb = new StringBuilder();
            int n = rng.Next(min, max + 1);
            for (int i = 0; i < n; i++)
            {
                int kind = rng.Next(6);
                if (kind < 3) sb.Append((char)rng.Next('a', 'z' + 1));
                else if (kind == 3) sb.Append((char)rng.Next(0x80, 0x800));
                else if (kind == 4) sb.Append((char)rng.Next(0x4E00, 0x9FFF));
                else sb.Append(char.ConvertFromUtf32(rng.Next(0x1F300, 0x1F64F)));
            }
            return sb.ToString();
        }

        /// <summary>The checks every reading must pass, whatever the buffer.</summary>
        private static void CheckOne(byte[] buffer, string context)
        {
            LinksetStoreError error = default;
            LinksetData data = null;
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                error = LinksetData.TryRead(buffer, out data);
            }
            catch (Exception e)
            {
                Assert.Fail(context + ": the reader threw " + e.GetType().Name);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(Enum.IsDefined(typeof(LinksetStoreError), error), Is.True, context);
            Assert.That(allocated, Is.LessThanOrEqualTo(buffer.Length + 512), context + ": no more than a copy of the buffer (and the store object)");

            if (error != LinksetStoreError.None)
            {
                Assert.That(data.IsEmpty, Is.True, context + ": a refused buffer is dropped whole");
                return;
            }

            // accepted: the index is at most four bytes a pair, the pairs are at most half the buffer, and the bytes re-encode to themselves
            byte[] again = data.ToBytes();
            if (buffer.Length == 0)
            {
                Assert.That(again, Is.Null, context);
                return;
            }

            Assert.That(again, Is.EqualTo(buffer), context + ": a copy");
            Assert.That(data.IndexBytes, Is.LessThanOrEqualTo(Math.Max(8, data.Count) * 4 + 4 * 8), context + ": the offset array is four bytes a pair");
            IReadOnlyList<LinksetPair> pairs = data.Pairs();
            Assert.That(LinksetData.Encode(pairs), Is.EqualTo(buffer), context + ": re-encoded byte for byte");
            Assert.That(pairs.Count, Is.EqualTo(data.Count));
            for (int i = 1; i < pairs.Count; i++)
                Assert.That(pairs[i - 1].Name.AsSpan().SequenceCompareTo(pairs[i].Name), Is.LessThan(0), context + ": strictly ascending");
            long cost = pairs.Sum(p => (long)p.Name.Length + p.Value.Length + (p.IsProtected ? 32 : 0));
            Assert.That(cost, Is.EqualTo(data.Cost));
            Assert.That(cost, Is.LessThanOrEqualTo(LinksetData.MaxCost));
        }

        [Test]
        public void RandomBuffersAreAcceptedOrRefusedWithOneDefinedFailure()
        {
            Random rng = new Random(20261129);
            for (int i = 0; i < 4000; i++)
            {
                byte[] buffer = new byte[rng.Next(0, 300)];
                rng.NextBytes(buffer);
                if (buffer.Length > 0 && rng.Next(3) != 0)
                    buffer[0] = 1;   // so most get past the version check
                CheckOne(buffer, "random #" + i);
            }
        }

        [Test]
        public void BitFlippedValidStoresAreAcceptedOrRefusedWithOneDefinedFailure()
        {
            Random rng = new Random(141160);
            int accepted = 0;
            int refused = 0;
            for (int i = 0; i < 1500; i++)
            {
                byte[] valid = RandomStore(rng, rng.Next(1, 25)).ToBytes();
                Assert.That(valid, Is.Not.Null);
                CheckOne(valid, "valid #" + i);

                byte[] mutated = (byte[])valid.Clone();
                int flips = rng.Next(1, 4);
                for (int f = 0; f < flips; f++)
                    mutated[rng.Next(mutated.Length)] ^= (byte)(1 << rng.Next(8));
                CheckOne(mutated, "bit-flipped #" + i);
                if (LinksetData.TryRead(mutated, out _) == LinksetStoreError.None) accepted++; else refused++;

                // and the shapes of truncation and growth: a cut buffer, a buffer with trailing bytes
                byte[] cut = new byte[rng.Next(0, valid.Length)];
                Array.Copy(valid, cut, cut.Length);
                CheckOne(cut, "truncated #" + i);
                byte[] grown = valid.Concat(Enumerable.Range(0, rng.Next(1, 40)).Select(_ => (byte)rng.Next(256))).ToArray();
                CheckOne(grown, "extended #" + i);
            }

            Assert.That(refused, Is.GreaterThan(100), "most flips break something");
            Assert.That(accepted, Is.GreaterThan(0), "and some land on a letter of a value and stay valid, which is the accepted-and-re-encoded case");
        }

        [Test]
        public void BuffersAtTheEdgesOfEveryLimitAreHandled()
        {
            CheckOne(new byte[LinksetData.MaxEncodedBytes], "all zero at the bound");
            byte[] allOnes = new byte[LinksetData.MaxEncodedBytes];
            allOnes[0] = 1;
            for (int i = 1; i < allOnes.Length; i++) allOnes[i] = 0xFF;
            CheckOne(allOnes, "all 0xFF at the bound");
            CheckOne(new byte[LinksetData.MaxEncodedBytes + 1], "over the bound");
            byte[] hugeLength = { 1, 0xFE, 0xFF, 0x7F, (byte)'a' };   // a name length of 1,048,575 in a buffer of 5
            CheckOne(hugeLength, "a huge length in a tiny buffer");
            byte[] hugeValue = { 1, 0x02, (byte)'a', 0xFF, 0xFF, 0x7F };
            CheckOne(hugeValue, "a huge value length");
        }

        [Test]
        public void AStoreBuiltByTheFunctionsAlwaysReadsBackAndReEncodesItself()
        {
            Random rng = new Random(5);
            for (int i = 0; i < 300; i++)
            {
                LinksetData d = RandomStore(rng, rng.Next(1, 60));
                for (int k = 0; k < 20; k++)
                {
                    string name = RandomText(rng, 1, 3);
                    switch (rng.Next(3))
                    {
                        case 0: d.Delete(name, out _); break;
                        case 1: d.Write(name, RandomText(rng, 1, 200), out _); break;
                        default: d.WriteProtected(name, RandomText(rng, 1, 30), "pw", out _); break;
                    }
                }
                byte[] bytes = d.ToBytes();
                if (bytes != null)
                    CheckOne(bytes, "built #" + i);
            }
        }
    }
}
