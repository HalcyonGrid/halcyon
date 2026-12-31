using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The linkset data store (ADR scripting/0003): the layout and its reader's refusals, the accounting, the order of names, the protected pairs and their
    /// checks, every function's rule at the store level, the patterns, and the merge of two stores when two linksets are linked.
    /// </summary>
    [TestFixture]
    public class LinksetDataTests
    {
        private static byte[] U(string s) { return Encoding.UTF8.GetBytes(s); }

        private static byte[] Varint(int v)
        {
            List<byte> b = new List<byte>();
            while (v >= 0x80) { b.Add((byte)(v | 0x80)); v >>= 7; }
            b.Add((byte)v);
            return b.ToArray();
        }

        /// <summary>One record, written by hand (not by the code under test).</summary>
        private static byte[] Rec(string name, string value, bool prot = false, byte fill = 0xAB)
        {
            List<byte> r = new List<byte>();
            byte[] n = U(name);
            byte[] v = U(value);
            r.AddRange(Varint((n.Length << 1) | (prot ? 1 : 0)));
            r.AddRange(n);
            r.AddRange(Varint(v.Length));
            r.AddRange(v);
            if (prot) r.AddRange(Enumerable.Repeat(fill, 32));
            return r.ToArray();
        }

        private static byte[] Store(params byte[][] records)
        {
            List<byte> b = new List<byte> { 1 };
            foreach (byte[] r in records) b.AddRange(r);
            return b.ToArray();
        }

        private static LinksetData Loaded(byte[] bytes)
        {
            Assert.That(LinksetData.TryRead(bytes, out LinksetData d), Is.EqualTo(LinksetStoreError.None));
            return d;
        }

        private static int W(LinksetData d, string n, string v) { return d.Write(n, v, out _); }
        private static int WP(LinksetData d, string n, string v, string pass) { return d.WriteProtected(n, v, pass, out _); }

        // ---------------------------------------------------------------- the reader

        [Test]
        public void ANoBytesBufferIsTheEmptyStoreAndWritesNothing()
        {
            Assert.That(LinksetData.TryRead(ReadOnlySpan<byte>.Empty, out LinksetData d), Is.EqualTo(LinksetStoreError.None));
            Assert.That(d.IsEmpty, Is.True);
            Assert.That(d.ToBytes(), Is.Null, "an empty store is no bytes at all, so an object without one is stored as before");
            Assert.That(d.Available, Is.EqualTo(131072));
        }

        [Test]
        public void AValidStoreReadsBackItsPairsAndWritesTheSameBytes()
        {
            byte[] bytes = Store(Rec("alpha", "1"), Rec("beta", "two"), Rec("zed", "é€\U0001F600"));
            LinksetData d = Loaded(bytes);

            Assert.That(d.Count, Is.EqualTo(3));
            Assert.That(d.Read("beta"), Is.EqualTo("two"));
            Assert.That(d.Read("zed"), Is.EqualTo("é€\U0001F600"));
            Assert.That(d.Cost, Is.EqualTo(5 + 1 + 4 + 3 + 3 + 9));
            Assert.That(d.ToBytes(), Is.EqualTo(bytes));
        }

        [Test]
        public void TheReaderGivesTheOneDefinedFailureForEachBadBuffer()
        {
            byte[] tooLong = new byte[LinksetData.MaxEncodedBytes + 1];
            tooLong[0] = 1;
            byte[] overlongVarint = { 1, 0x82, 0x00, (byte)'a', 0x01, (byte)'b' };   // 2 written as two bytes
            byte[] fourByteVarint = { 1, 0x82, 0x80, 0x80, 0x00, (byte)'a', 0x01, (byte)'b' };
            byte[] badUtf8Name = Store(Rec("a", "b")); badUtf8Name[2] = 0xFF;
            byte[] badUtf8Value = Store(Rec("a", "b")); badUtf8Value[4] = 0xC0;
            byte[] surrogateInUtf8 = Store(Rec("a", "b")); surrogateInUtf8 = new byte[] { 1, 0x02, (byte)'a', 0x03, 0xED, 0xA0, 0x80 };

            Dictionary<string, (byte[] bytes, LinksetStoreError error)> cases = new Dictionary<string, (byte[], LinksetStoreError)>
            {
                ["too long, refused unread"] = (tooLong, LinksetStoreError.TooLong),
                ["version 0"] = (new byte[] { 0, 2, (byte)'a', 1, (byte)'b' }, LinksetStoreError.BadVersion),
                ["version 2"] = (new byte[] { 2, 2, (byte)'a', 1, (byte)'b' }, LinksetStoreError.BadVersion),
                ["version only"] = (new byte[] { 1 }, LinksetStoreError.NoPairs),
                ["overlong varint"] = (overlongVarint, LinksetStoreError.BadVarint),
                ["four byte varint"] = (fourByteVarint, LinksetStoreError.BadVarint),
                ["a length past the end"] = (new byte[] { 1, 0x0A, (byte)'a' }, LinksetStoreError.Truncated),
                ["a value past the end"] = (new byte[] { 1, 0x02, (byte)'a', 0x05, (byte)'b' }, LinksetStoreError.Truncated),
                ["a protected pair with no check"] = (new byte[] { 1, 0x03, (byte)'a', 0x01, (byte)'b', 1, 2, 3 }, LinksetStoreError.Truncated),
                ["a length that stops"] = (new byte[] { 1, 0x82 }, LinksetStoreError.Truncated),
                ["an empty name"] = (new byte[] { 1, 0x00, 0x01, (byte)'b' }, LinksetStoreError.EmptyName),
                ["an empty value"] = (new byte[] { 1, 0x02, (byte)'a', 0x00 }, LinksetStoreError.EmptyValue),
                ["invalid UTF-8 in a name"] = (badUtf8Name, LinksetStoreError.BadUtf8),
                ["invalid UTF-8 in a value"] = (badUtf8Value, LinksetStoreError.BadUtf8),
                ["an encoded surrogate"] = (surrogateInUtf8, LinksetStoreError.BadUtf8),
                ["names out of order"] = (Store(Rec("b", "1"), Rec("a", "1")), LinksetStoreError.NotAscending),
                ["a repeated name"] = (Store(Rec("a", "1"), Rec("a", "2")), LinksetStoreError.NotAscending),
                ["over the size limit"] = (Store(Rec("a", new string('x', 70000)), Rec("b", new string('x', 61073))), LinksetStoreError.TooLarge),
            };

            foreach (KeyValuePair<string, (byte[] bytes, LinksetStoreError error)> c in cases)
            {
                LinksetStoreError e = LinksetData.TryRead(c.Value.bytes, out LinksetData d);
                Assert.That(e, Is.EqualTo(c.Value.error), c.Key);
                Assert.That(d.IsEmpty, Is.True, c.Key + ": a store that fails is dropped whole");
            }
        }

        [Test]
        public void TheLimitIsExactlyOneHundredThirtyOneThousandSeventyTwoBytes()
        {
            byte[] oneOver = Store(Rec("a", new string('x', 70000)), Rec("b", new string('x', 61071)));   // costs 70001 + 61072 = 131073
            Assert.That(LinksetData.TryRead(oneOver, out _), Is.EqualTo(LinksetStoreError.TooLarge), "131073 is refused");

            byte[] exact = Store(Rec("a", new string('x', 70000)), Rec("b", new string('x', 61070)));   // 70001 + 61071 = 131072
            LinksetData d = Loaded(exact);
            Assert.That(d.Cost, Is.EqualTo(131072));
            Assert.That(d.Available, Is.EqualTo(0));
        }

        [Test]
        public void AProtectedPairKeepsItsThirtyTwoByteCheckAndCostsThatMuch()
        {
            LinksetData d = Loaded(Store(Rec("k", "v", true, 0x5A)));

            Assert.That(d.Cost, Is.EqualTo(1 + 1 + 32));
            Assert.That(d.Read("k"), Is.EqualTo(string.Empty), "a protected pair is not read without its pass phrase");
            Assert.That(d.ToBytes(), Is.EqualTo(Store(Rec("k", "v", true, 0x5A))));
        }

        [Test]
        public void AFullStoreOfManyShortPairsFitsTheBoundAndReadsQuickly()
        {
            // The densest store a reader can be given: the shortest names there are (128 of one byte, then ones of two and three bytes), each with a one-byte value, up to the cost limit.
            // (The layout's bound of 262,145 bytes is the cost limit with every pair at four bytes of record for two of cost; distinct names cannot all be one byte, so a real store stays well under it.)
            List<byte[]> records = new List<byte[]>();
            int cost = 0;
            for (int c = 1; c < 128; c++) { records.Add(Rec(((char)c).ToString(), "v")); cost += 2; }
            for (int cp = 0x80; cp < 0x800; cp++) { records.Add(Rec(char.ConvertFromUtf32(cp), "v")); cost += 3; }
            for (int cp = 0x800; cp < 0xFFFF && cost + 4 <= 131072; cp++)
            {
                if (cp >= 0xD800 && cp <= 0xDFFF) continue;
                records.Add(Rec(char.ConvertFromUtf32(cp), "v"));
                cost += 4;
            }
            byte[] bytes = Store(records.ToArray());
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(LinksetData.MaxEncodedBytes));

            // The reader is one pass over the bytes that allocates nothing (well under a millisecond; the bound is for a reader that has gone quadratic in the pairs, which takes about a second). A wall-clock
            // bound is the only way to say that, so it is the best of five reads, which a thread the machine descheduled for the length of one read cannot fail, and wide, not the 50 ms of the name.
            LinksetData d = null;
            double bestMs = double.MaxValue;
            for (int run = 0; run < 5; run++)
            {
                Stopwatch clock = Stopwatch.StartNew();
                d = Loaded(bytes);
                clock.Stop();
                bestMs = Math.Min(bestMs, clock.Elapsed.TotalMilliseconds);
            }

            Assert.That(d.Cost, Is.LessThanOrEqualTo(131072));
            Assert.That(d.Count, Is.GreaterThan(30000));
            Assert.That(d.ToBytes(), Is.EqualTo(bytes));
            Assert.That(bestMs, Is.LessThan(250.0), "the best of five reads of a full store");
        }

        // ---------------------------------------------------------------- accounting

        [Test]
        public void ACostIsTheNameAndValueInUtf8WithOneToFourByteCharacters()
        {
            LinksetData d = Quiet();

            Assert.That(W(d, "a", "b"), Is.EqualTo(LinksetData.Ok));                                  // 1 + 1
            Assert.That(W(d, "é", "é"), Is.EqualTo(LinksetData.Ok));                        // 2 + 2
            Assert.That(W(d, "€", "€"), Is.EqualTo(LinksetData.Ok));                        // 3 + 3
            Assert.That(W(d, "\U0001F600", "\U0001F600"), Is.EqualTo(LinksetData.Ok));                // 4 + 4

            Assert.That(d.Cost, Is.EqualTo(2 + 4 + 6 + 8));
            Assert.That(d.Available, Is.EqualTo(131072 - 20));
        }

        [Test]
        public void AProtectedPairCostsThirtyTwoMoreAndThePassPhraseIsNotCounted()
        {
            LinksetData d = Quiet();

            WP(d, "k", "v", "a pass phrase of some length");

            Assert.That(d.Cost, Is.EqualTo(1 + 1 + 32));
        }

        [Test]
        public void ALoneSurrogateIsStoredCountedAndReadBackAsTheReplacementCharacter()
        {
            LinksetData d = Quiet();
            string loneHigh = "x\uD83D";
            string loneLow = "\uDE00y";

            Assert.That(d.Write(loneHigh, loneLow, out LinksetEvent evt), Is.EqualTo(LinksetData.Ok));

            Assert.That(d.Cost, Is.EqualTo(4 + 4), "x and U+FFFD, U+FFFD and y: 1 + 3 each");
            Assert.That(d.Read("x�"), Is.EqualTo("�y"));
            Assert.That(evt.Name, Is.EqualTo("x�"));
            Assert.That(evt.Value, Is.EqualTo("�y"));
            Assert.That(LinksetData.TryRead(d.ToBytes(), out _), Is.EqualTo(LinksetStoreError.None), "what is stored is valid UTF-8");
        }

        [Test]
        public void AWriteThatDoesNotFitIsRefusedAndChangesNothing()
        {
            LinksetData d = Quiet();
            Assert.That(W(d, "big", new string('x', 131072 - 3)), Is.EqualTo(LinksetData.Ok));
            Assert.That(d.Available, Is.EqualTo(0), "exactly full is allowed");
            byte[] before = d.ToBytes();

            Assert.That(W(d, "n", "v"), Is.EqualTo(LinksetData.EMemory));
            Assert.That(W(d, "big", new string('x', 131072 - 3 + 1)), Is.EqualTo(LinksetData.EMemory), "a replacement that does not fit");

            Assert.That(d.ToBytes(), Is.EqualTo(before), "the old pair stays");
        }

        [Test]
        public void ReplacingAValueWithAShorterOneFreesTheDifference()
        {
            LinksetData d = Quiet();
            W(d, "k", new string('x', 1000));
            Assert.That(W(d, "k", "y"), Is.EqualTo(LinksetData.Ok));
            Assert.That(d.Cost, Is.EqualTo(2));
        }

        // ---------------------------------------------------------------- the order of names

        [Test]
        public void NamesAreOrderedByTheirUtf8BytesWhichIsCodePointOrder()
        {
            LinksetData d = Quiet();
            foreach (string n in new[] { "b", "a", "B", "A", "é", "€", "�", "\U0001F600", "1", "_", "ab", "a" })
                W(d, n, "v");

            string[] keys = d.ListKeys(0, 0);

            Assert.That(keys, Is.EqualTo(new[] { "1", "A", "B", "_", "a", "ab", "b", "é", "€", "�", "\U0001F600" }));
        }

        [Test]
        public void ACharacterOutsideTheBasicMultilingualPlaneSortsAfterTheReplacementCharacter()
        {
            LinksetData d = Quiet();
            W(d, "\U0001F600", "v");
            W(d, "�", "v");
            W(d, "～", "v");

            Assert.That(d.ListKeys(0, 0), Is.EqualTo(new[] { "～", "�", "\U0001F600" }));
        }

        // ---------------------------------------------------------------- writing

        [Test]
        public void WritingFollowsTheDocumentedCodes()
        {
            LinksetData d = Quiet();

            Assert.That(d.Write("", "v", out LinksetEvent none), Is.EqualTo(LinksetData.ENoKey));
            Assert.That(none.Raised, Is.False);
            Assert.That(d.Write("k", "", out none), Is.EqualTo(LinksetData.NotFound), "an empty value for a name that is not there");

            Assert.That(d.Write("k", "v", out LinksetEvent made), Is.EqualTo(LinksetData.Ok));
            Assert.That((made.Action, made.Name, made.Value), Is.EqualTo((LinksetData.ActionUpdate, "k", "v")));

            Assert.That(d.Write("k", "v", out none), Is.EqualTo(LinksetData.NoUpdate));
            Assert.That(none.Raised, Is.False, "a write that changes nothing raises no event");

            Assert.That(d.Write("k", "w", out made), Is.EqualTo(LinksetData.Ok));
            Assert.That(made.Value, Is.EqualTo("w"));

            Assert.That(d.Write("k", "", out LinksetEvent gone), Is.EqualTo(LinksetData.Ok), "an empty value deletes");
            Assert.That((gone.Action, gone.Name, gone.Value), Is.EqualTo((LinksetData.ActionDelete, "k", string.Empty)));
            Assert.That(d.IsEmpty, Is.True);
        }

        [Test]
        public void ACaseSensitiveNameIsAnotherName()
        {
            LinksetData d = Quiet();
            W(d, "Key", "1");
            W(d, "key", "2");

            Assert.That(d.Read("Key"), Is.EqualTo("1"));
            Assert.That(d.Read("key"), Is.EqualTo("2"));
            Assert.That(d.Count, Is.EqualTo(2));
        }

        [Test]
        public void NulAControlCharacterANewlineAndACommaAreStoredUnchanged()
        {
            LinksetData d = Quiet();
            string name = "a\0b,c\nd\u0001";
            string value = "v\0\r\n,\t";

            Assert.That(W(d, name, value), Is.EqualTo(LinksetData.Ok));

            Assert.That(d.Read(name), Is.EqualTo(value));
        }

        [Test]
        public void ManyWritesKeepTheIndexAndTheBufferInStep()
        {
            Random rng = new Random(7);
            SortedDictionary<string, string> model = new SortedDictionary<string, string>(StringComparer.Ordinal);
            LinksetData d = Quiet();
            for (int i = 0; i < 3000; i++)
            {
                string name = "k" + rng.Next(400);
                int op = rng.Next(4);
                if (op == 0)
                {
                    Assert.That(d.Delete(name, out _), Is.EqualTo(model.Remove(name) ? LinksetData.Ok : LinksetData.NotFound));
                }
                else
                {
                    string value = new string((char)('a' + rng.Next(26)), 1 + rng.Next(30));
                    int expected = model.TryGetValue(name, out string old) && old == value ? LinksetData.NoUpdate : LinksetData.Ok;
                    Assert.That(d.Write(name, value, out _), Is.EqualTo(expected));
                    model[name] = value;
                }
            }

            Assert.That(d.ListKeys(0, 0), Is.EqualTo(model.Keys.ToArray()).AsCollection);
            foreach (KeyValuePair<string, string> kv in model)
                Assert.That(d.Read(kv.Key), Is.EqualTo(kv.Value));
            Assert.That(d.Cost, Is.EqualTo(model.Sum(kv => Encoding.UTF8.GetByteCount(kv.Key) + Encoding.UTF8.GetByteCount(kv.Value))));
            Assert.That(LinksetData.TryRead(d.ToBytes(), out LinksetData reread), Is.EqualTo(LinksetStoreError.None), "what the writes made is a valid store");
            Assert.That(reread.ToBytes(), Is.EqualTo(d.ToBytes()));
        }

        // ---------------------------------------------------------------- protection

        [Test]
        public void AProtectedPairIsReadChangedAndDeletedOnlyWithItsPassPhrase()
        {
            LinksetData d = Quiet();
            Assert.That(d.WriteProtected("secret", "v1", "pw", out LinksetEvent made), Is.EqualTo(LinksetData.Ok));
            Assert.That((made.Action, made.Name, made.Value), Is.EqualTo((LinksetData.ActionUpdate, "secret", string.Empty)), "the event's value is always empty for a protected pair");

            Assert.That(d.Read("secret"), Is.EqualTo(string.Empty));
            Assert.That(d.ReadProtected("secret", "pw"), Is.EqualTo("v1"));
            Assert.That(d.ReadProtected("secret", "other"), Is.EqualTo(string.Empty));
            Assert.That(d.ReadProtected("secret", ""), Is.EqualTo(string.Empty));

            Assert.That(d.Write("secret", "x", out LinksetEvent e1), Is.EqualTo(LinksetData.EProtected), "a plain write of it, whatever the value");
            Assert.That(d.Write("secret", "", out e1), Is.EqualTo(LinksetData.EProtected), "even an empty one");
            Assert.That(e1.Raised, Is.False);
            Assert.That(d.WriteProtected("secret", "x", "other", out e1), Is.EqualTo(LinksetData.EProtected), "the wrong pass phrase");
            Assert.That(d.Delete("secret", out e1), Is.EqualTo(LinksetData.EProtected));
            Assert.That(d.DeleteProtected("secret", "other", out e1), Is.EqualTo(LinksetData.EProtected));
            Assert.That(e1.Raised, Is.False, "no event for a refusal");
            Assert.That(d.ReadProtected("secret", "pw"), Is.EqualTo("v1"), "nothing changed");

            Assert.That(d.WriteProtected("secret", "v2", "pw", out LinksetEvent changed), Is.EqualTo(LinksetData.Ok));
            Assert.That(changed.Value, Is.EqualTo(string.Empty));
            Assert.That(d.ReadProtected("secret", "pw"), Is.EqualTo("v2"));
            Assert.That(d.WriteProtected("secret", "v2", "pw", out _), Is.EqualTo(LinksetData.NoUpdate));

            Assert.That(d.DeleteProtected("secret", "pw", out LinksetEvent gone), Is.EqualTo(LinksetData.Ok));
            Assert.That((gone.Action, gone.Name, gone.Value), Is.EqualTo((LinksetData.ActionDelete, "secret", string.Empty)));
            Assert.That(d.IsEmpty, Is.True);
        }

        [Test]
        public void ARightPassPhraseWithAnEmptyValueDeletesAProtectedPair()
        {
            LinksetData d = Quiet();
            WP(d, "s", "v", "pw");

            Assert.That(d.WriteProtected("s", "", "pw", out LinksetEvent gone), Is.EqualTo(LinksetData.Ok));
            Assert.That(gone.Action, Is.EqualTo(LinksetData.ActionDelete));
            Assert.That(d.IsEmpty, Is.True);
            Assert.That(d.WriteProtected("s", "", "pw", out _), Is.EqualTo(LinksetData.NotFound));
        }

        [Test]
        public void AnEmptyPassPhraseMakesAnOrdinaryWrite()
        {
            LinksetData d = Quiet();

            Assert.That(d.WriteProtected("k", "v", "", out LinksetEvent evt), Is.EqualTo(LinksetData.Ok));

            Assert.That(d.Read("k"), Is.EqualTo("v"), "not protected");
            Assert.That(evt.Value, Is.EqualTo("v"));
            Assert.That(d.Cost, Is.EqualTo(2));
        }

        [Test]
        public void AProtectedWriteOfAnUnprotectedPairTakesItAndCostsThirtyTwoMore()
        {
            LinksetData d = Quiet();
            W(d, "k", "v");

            Assert.That(d.WriteProtected("k", "v", "pw", out LinksetEvent evt), Is.EqualTo(LinksetData.Ok), "even with the same value");
            Assert.That(evt.Value, Is.EqualTo(string.Empty));

            Assert.That(d.Read("k"), Is.EqualTo(string.Empty));
            Assert.That(d.ReadProtected("k", "pw"), Is.EqualTo("v"));
            Assert.That(d.Cost, Is.EqualTo(2 + 32));
        }

        [Test]
        public void ReadingAndDeletingAnUnprotectedPairWithAPassPhraseIsAllowed()
        {
            LinksetData d = Quiet();
            W(d, "k", "v");

            Assert.That(d.ReadProtected("k", "anything"), Is.EqualTo("v"));
            Assert.That(d.DeleteProtected("k", "anything", out _), Is.EqualTo(LinksetData.Ok));
            Assert.That(d.DeleteProtected("k", "anything", out _), Is.EqualTo(LinksetData.NotFound));
        }

        [Test]
        public void TheCheckIsTheSha256OfPrefixNameAndPassPhraseAndMovesWithItsPair()
        {
            LinksetData d = Quiet();
            WP(d, "name", "value", "pw");
            byte[] expected;
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                expected = sha.ComputeHash(U("halcyon-lsd-1").Concat(new byte[] { 0 }).Concat(U("name")).Concat(new byte[] { 0 }).Concat(U("pw")).ToArray());

            LinksetPair pair = d.Pairs().Single();
            Assert.That(pair.Check, Is.EqualTo(expected));

            LinksetData copy = d.Copy();
            Assert.That(copy.ReadProtected("name", "pw"), Is.EqualTo("value"), "a copy keeps the check");
            LinksetData reread = Loaded(d.ToBytes());
            Assert.That(reread.ReadProtected("name", "pw"), Is.EqualTo("value"), "and so does a read of the stored form");

            WP(d, "other", "value", "pw");
            Assert.That(d.Pairs().First(p => Encoding.UTF8.GetString(p.Name) == "other").Check, Is.Not.EqualTo(expected), "the name is in the check, so the same pass phrase differs per pair");
        }

        [Test]
        public void AnEmptyPassPhraseOpensNoProtectedPairEvenOneWhoseCheckWasMadeFromIt()
        {
            // no function makes such a pair, but a hand-made archive could carry one
            byte[] check;
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                check = sha.ComputeHash(U("halcyon-lsd-1").Concat(new byte[] { 0 }).Concat(U("k")).Concat(new byte[] { 0 }).ToArray());
            List<byte> bytes = new List<byte> { 1, 0x03, (byte)'k', 0x01, (byte)'v' };
            bytes.AddRange(check);
            LinksetData d = Loaded(bytes.ToArray());

            Assert.That(d.ReadProtected("k", ""), Is.EqualTo(string.Empty));
            Assert.That(d.DeleteProtected("k", "", out _), Is.EqualTo(LinksetData.EProtected));
        }

        [Test]
        public void NoPassPhraseIsInAnyStoredByte()
        {
            LinksetData d = Quiet();
            WP(d, "name", "value", "hunter2-sentinel-pass");

            byte[] bytes = d.ToBytes();

            Assert.That(Encoding.Latin1.GetString(bytes), Does.Not.Contain("hunter2"));
        }

        // ---------------------------------------------------------------- listing and counting

        [Test]
        public void ListingPagesFromStartAndWholeWhenCountIsBelowOne()
        {
            LinksetData d = Quiet();
            foreach (string n in new[] { "c", "a", "d", "b", "e" }) W(d, n, "v");

            Assert.That(d.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b", "c", "d", "e" }));
            Assert.That(d.ListKeys(0, -3), Is.EqualTo(new[] { "a", "b", "c", "d", "e" }));
            Assert.That(d.ListKeys(1, 2), Is.EqualTo(new[] { "b", "c" }));
            Assert.That(d.ListKeys(3, 10), Is.EqualTo(new[] { "d", "e" }));
            Assert.That(d.ListKeys(5, 1), Is.Empty, "a start past the end");
            Assert.That(d.ListKeys(99, 1), Is.Empty);
            Assert.That(d.ListKeys(-4, 2), Is.EqualTo(new[] { "a", "b" }), "a negative start is 0");
        }

        [Test]
        public void ProtectedNamesAreListedAndCounted()
        {
            LinksetData d = Quiet();
            W(d, "a", "1");
            WP(d, "b", "2", "pw");

            Assert.That(d.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(d.Count, Is.EqualTo(2));
            LinksetPattern p = Pat("^b$");
            Assert.That(d.TryCountFound(p, out int found) && found == 1, Is.True);
        }

        [Test]
        public void ResetRemovesEverythingProtectedPairsTooAndTheEventIsRaisedEvenWhenEmpty()
        {
            LinksetData d = Quiet();
            W(d, "a", "1");
            WP(d, "b", "2", "pw");

            LinksetEvent evt = d.Reset();

            Assert.That((evt.Raised, evt.Action, evt.Name, evt.Value), Is.EqualTo((true, LinksetData.ActionReset, string.Empty, string.Empty)));
            Assert.That(d.IsEmpty, Is.True);
            Assert.That(d.Available, Is.EqualTo(131072));
            Assert.That(d.Reset().Raised, Is.True, "an empty store raises it as well");
        }

        // ---------------------------------------------------------------- patterns

        /// <summary>A pattern whose matches have no time limit of their own (see <see cref="Quiet"/>: the tests that use it are about what is matched; the two that are about the limits use <see cref="PatTimed"/>).</summary>
        private static LinksetPattern Pat(string text)
        {
            Assert.That(LinksetPattern.TryCreate(text, out LinksetPattern p, System.Text.RegularExpressions.Regex.InfiniteMatchTimeout), Is.True, text);
            return p;
        }

        /// <summary>A pattern as a script gets it, with the match timeout of the budget.</summary>
        private static LinksetPattern PatTimed(string text)
        {
            Assert.That(LinksetPattern.TryCreate(text, out LinksetPattern p), Is.True, text);
            return p;
        }

        /// <summary>
        /// A store whose scan budget is measured with a frozen clock: these tests are about what a pattern matches, not about how long a scan took, and on a machine under load a thread that is
        /// descheduled for ten milliseconds (or one that builds the pattern's shorter-timeout regex inside the budget) would otherwise spend the whole budget on three short names. The budget itself
        /// is tested with the real clock, in the tests that say so.
        /// </summary>
        private static LinksetData Quiet()
        {
            return new LinksetData { Clock = () => 0L };
        }

        private static LinksetData Names(params string[] names)
        {
            LinksetData d = Quiet();
            foreach (string n in names) W(d, n, "v");
            return d;
        }

        private static string[] Find(LinksetData d, string pattern, int start = 0, int count = 0)
        {
            Assert.That(d.TryFindKeys(Pat(pattern), start, count, out string[] keys), Is.True);
            return keys;
        }

        [Test]
        public void APatternIsASearchAnywhereInTheNameAndAnchorsMeanWhatTheyShow()
        {
            LinksetData d = Names("apple", "pineapple", "grape", "Apple");

            Assert.That(Find(d, "apple"), Is.EqualTo(new[] { "apple", "pineapple" }));
            Assert.That(Find(d, "^apple$"), Is.EqualTo(new[] { "apple" }));
            Assert.That(Find(d, "^ap"), Is.EqualTo(new[] { "apple" }));
            Assert.That(Find(d, "ple$"), Is.EqualTo(new[] { "Apple", "apple", "pineapple" }));
        }

        [Test]
        public void ALeadingCaseInsensitiveFlagWorks()
        {
            LinksetData d = Names("Apple", "apple", "grape");

            Assert.That(Find(d, "(?i)^APPLE$"), Is.EqualTo(new[] { "Apple", "apple" }));
        }

        [Test]
        public void TheCheatSheetsRegularExpressionPartsWork()
        {
            LinksetData d = Names("a1", "a22", "b_c", "b c", "word", "two words", "aab", "ab");

            Assert.That(Find(d, @"^a\d+$"), Is.EqualTo(new[] { "a1", "a22" }));
            Assert.That(Find(d, @"^b\wc$"), Is.EqualTo(new[] { "b_c" }));
            Assert.That(Find(d, @"^b\sc$"), Is.EqualTo(new[] { "b c" }));
            Assert.That(Find(d, @"\bwords\b"), Is.EqualTo(new[] { "two words" }));
            Assert.That(Find(d, "^(a1|ab)$"), Is.EqualTo(new[] { "a1", "ab" }));
            Assert.That(Find(d, "^a{2}b$"), Is.EqualTo(new[] { "aab" }));
            Assert.That(Find(d, "^a.*?2$"), Is.EqualTo(new[] { "a22" }), "a non-greedy repeat");
            Assert.That(Find(d, @"^(a)\1b$"), Is.EqualTo(new[] { "aab" }), "a back-reference");
            Assert.That(Find(d, "^a(?=2)"), Is.EqualTo(new[] { "a22" }), "a look-ahead");
        }

        [TestCase("alpha", "a", "1", true)]
        [TestCase("digit", "7", "x", true)]
        [TestCase("alnum", "a", "-", true)]
        [TestCase("upper", "A", "a", true)]
        [TestCase("lower", "a", "A", true)]
        [TestCase("space", " ", "x", true)]
        [TestCase("blank", "\t", "x", true)]
        [TestCase("punct", "!", "a", true)]
        [TestCase("xdigit", "f", "g", true)]
        [TestCase("cntrl", "\u0001", "a", true)]
        [TestCase("print", "a", "\u0001", true)]
        [TestCase("graph", "a", " ", true)]
        [TestCase("word", "_", "-", true)]
        public void EachPosixClassOfTheCheatSheetMatchesItsAsciiRange(string cls, string yes, string no, bool unused)
        {
            LinksetData d = Names(yes, no);

            Assert.That(Find(d, "^[[:" + cls + ":]]$"), Does.Contain(yes), cls);
            Assert.That(Find(d, "^[[:" + cls + ":]]$"), Does.Not.Contain(no), cls);
            Assert.That(Find(d, "^[^[:" + cls + ":]]$"), Does.Contain(no), "negated " + cls);
        }

        [Test]
        public void APosixClassCombinesWithOtherBracketContentAndLeavesEscapedBracketsAlone()
        {
            LinksetData d = Names("a", "5", "-", "[");

            Assert.That(Find(d, "^[[:alpha:]-]$"), Is.EqualTo(new[] { "-", "a" }));
            Assert.That(Find(d, @"^\[$"), Is.EqualTo(new[] { "[" }));
            Assert.That(Find(d, "^[[:digit:][]$"), Is.EqualTo(new[] { "5", "[" }));
        }

        [Test]
        public void NetClassSubtractionIsLeftAloneEvenWhenAPosixClassIsInThePatternToo()
        {
            LinksetData d = Names("b7", "a7", "e7", "b", "z9");

            Assert.That(Find(d, "^[a-z-[aeiou]][[:digit:]]$"), Is.EqualTo(new[] { "b7", "z9" }), "the first class is a to z less the vowels, as .NET reads it");
            Assert.That(Find(d, "^[a-z-[aeiou]]$"), Is.EqualTo(new[] { "b" }), "and without a POSIX class in the pattern, as before");
            Assert.That(Find(d, "^[[:alpha:]-[aeiou]]7$"), Is.EqualTo(new[] { "b7" }), "a POSIX class on the left of a subtraction");
        }

        [Test]
        public void AnUnknownPosixClassIsAnInvalidPatternNotALiteralSet()
        {
            Assert.That(LinksetPattern.TryCreate("[[:bogus:]]", out _), Is.False);
            Assert.That(LinksetPattern.TryCreate("^[a[:digitt:]]$", out _), Is.False);
            Assert.That(LinksetPattern.TryCreate("[[:^alpha:]]", out _), Is.False, "a negated class is not in the cheat sheet");
            Assert.That(LinksetPattern.TryCreate("[[:alpha:]]", out _), Is.True);
            Assert.That(LinksetPattern.TryCreate("[[:alpha]", out _), Is.True, "no closing :] is a plain set, as in POSIX");
            Assert.That(LinksetPattern.TryCreate("\\[:bogus:]", out _), Is.True, "outside a bracket expression nothing is a class");
        }

        [Test]
        public void AnInvalidPatternDoesNotCompileAndALongOneNeither()
        {
            Assert.That(LinksetPattern.TryCreate("(", out _), Is.False);
            Assert.That(LinksetPattern.TryCreate("[a", out _), Is.False);
            Assert.That(LinksetPattern.TryCreate("*a", out _), Is.False);
            Assert.That(LinksetPattern.TryCreate(new string('a', 1024), out _), Is.True);
            Assert.That(LinksetPattern.TryCreate(new string('a', 1025), out _), Is.False);
            Assert.That(LinksetPattern.TryCreate(string.Concat(Enumerable.Repeat("\U0001F600", 1024)), out _), Is.True, "1024 code points, 2048 UTF-16 units");
            Assert.That(LinksetPattern.TryCreate(string.Concat(Enumerable.Repeat("\U0001F600", 1025)), out _), Is.False, "counted in code points");
        }

        [Test]
        public void FindingPagesLikeListing()
        {
            LinksetData d = Names("k1", "k2", "k3", "k4", "x");

            Assert.That(Find(d, "^k", 1, 2), Is.EqualTo(new[] { "k2", "k3" }));
            Assert.That(Find(d, "^k", 2, 0), Is.EqualTo(new[] { "k3", "k4" }));
            Assert.That(Find(d, "^k", 4, 5), Is.Empty, "start at the end");
            Assert.That(Find(d, "^k", 9, 5), Is.Empty);
            Assert.That(Find(d, "^k", -2, 1), Is.EqualTo(new[] { "k1" }), "a negative start is 0");
            Assert.That(d.TryCountFound(Pat("^k"), out int n) && n == 4, Is.True);
        }

        [Test]
        public void ACatastrophicPatternIsStoppedByTheBudgetAndChangesNothing()
        {
            LinksetData d = Names("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!", "b");
            d.Clock = null;   // the real clock: the budget is what this test is about
            LinksetPattern evil = PatTimed("^(a+)+$");
            byte[] before = d.ToBytes();

            Stopwatch clock = Stopwatch.StartNew();
            bool found = d.TryFindKeys(evil, 0, 0, out string[] keys);
            bool counted = d.TryCountFound(evil, out int count);
            bool deleted = d.TryDeleteFound(evil, "", out int n, out int p, out LinksetEvent evt);
            clock.Stop();

            Assert.That(found, Is.False);
            Assert.That(keys, Is.Empty);
            Assert.That(counted, Is.False);
            Assert.That(deleted, Is.False);
            Assert.That((n, p, evt.Raised), Is.EqualTo((0, 0, false)));
            Assert.That(d.ToBytes(), Is.EqualTo(before), "DeleteFound is all or nothing");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(2000), "the budget stops it");
        }

        [Test]
        public void ManyNamesThatEachTakeSeveralMillisecondsStillEndTheCallNearTheBudget()
        {
            // The budget is for the whole call, not for each match. Names that each cost several milliseconds to fail, 200 of them, would take 100 to 240 ms. That is a statement
            // about the work and not about the wall clock, which on a loaded machine says nothing about the code (the probe asserted 45 ms and was the one test of the budget that could fail on load): the
            // clock is simulated and each reading is 3 ms later than the last, the cost of a name, and the pattern has no match timeout of its own, so that only the call's budget can end the call. The scan
            // reads the clock once at the start and once for each name, so with a budget of 10 ms the call ends at the fifth reading, after three names, and not after 200.
            // It may end sooner: a match gets no more real time than the budget has left, 5 ms and then 2, and a loaded machine can take a thread away for that long.
            LinksetPattern slow = Pat("^(a+)+$");
            LinksetData d = new LinksetData();
            for (int i = 0; i < 200; i++)
                d.Write("aaaa!" + i.ToString("D3"), "v", out _);
            long ticks = 0;
            int readings = 0;
            long threeMilliseconds = Stopwatch.Frequency * 3 / 1000;
            d.Clock = () => { readings++; return ticks += threeMilliseconds; };

            for (int run = 0; run < 3; run++)
            {
                readings = 0;
                bool counted = d.TryCountFound(slow, out int count);
                Assert.That(readings, Is.InRange(2, 5), "count: the start, then a name each, the fourth reading of a name is past the 10 ms");
                readings = 0;
                bool found = d.TryFindKeys(slow, 0, 0, out string[] keys);
                Assert.That(readings, Is.InRange(2, 5), "find");
                readings = 0;
                bool deleted = d.TryDeleteFound(slow, "", out int n, out _, out _);
                Assert.That(readings, Is.InRange(2, 5), "delete");

                Assert.That((counted, found, deleted), Is.EqualTo((false, false, false)), "over the budget: the empty answer");
                Assert.That(d.Count, Is.EqualTo(200), "nothing deleted");
            }
        }

        [Test]
        public void AnOrdinaryPatternOnALargeStoreOfShortNamesFitsTheBudget()
        {
            LinksetData d = new LinksetData();
            // 10,000 names: a full store (30,000 or so) took 6.4 ms in a Release build when the budget was made per call (docs/lsl-coverage.md)
            for (int cp = 0x4E00; cp < 0x4E00 + 10000; cp++)
                d.Write(char.ConvertFromUtf32(cp), "v", out _);
            Assert.That(d.Count, Is.EqualTo(10000));

            // The claim is that the budget is for the whole call and an ordinary match costs far less than a name's share of it, so the scan reaches the end. That is a statement about the work, not
            // the wall clock (which on a loaded machine, or in a Debug build, says nothing about the code): the clock is simulated, and advances by half a microsecond, the nominal cost of one
            // short name's match (about 0.2 us measured in a Release build), at every reading, which the scan makes once for each name. Ten thousand names are then 5 ms of the 10 ms budget; a scan
            // that took the budget for each name, or read the clock more than twice a name, would fail on this clock whatever the machine.
            long ticks = 0;
            long halfMicrosecond = Stopwatch.Frequency / 2_000_000;
            d.Clock = () => ticks += halfMicrosecond;
            Stopwatch real = Stopwatch.StartNew();
            bool ok = d.TryCountFound(Pat("^[一-丐]$"), out int count);
            real.Stop();

            TestContext.Out.WriteLine("[linkset data scan] 10,000 names, an ordinary pattern: {0:F1} ms real, {1:F1} ms on the simulated clock", real.Elapsed.TotalMilliseconds, ticks * 1000.0 / Stopwatch.Frequency);
            Assert.That(ok, Is.True);
            Assert.That(count, Is.EqualTo(17));
            Assert.That(ticks * 1000.0 / Stopwatch.Frequency, Is.LessThan(LinksetData.ScanBudgetMilliseconds), "the scan stayed inside its budget, read once a name");
        }

        // ---------------------------------------------------------------- DeleteFound

        [Test]
        public void DeleteFoundDeletesUnprotectedAndRightPassPairsAndCountsTheRest()
        {
            LinksetData d = new LinksetData();
            W(d, "k_a", "1");
            W(d, "k_b", "2");
            WP(d, "k_c", "3", "pw");
            WP(d, "k_d", "4", "other");
            W(d, "keep", "5");

            Assert.That(d.TryDeleteFound(Pat("^k_"), "pw", out int deleted, out int left, out LinksetEvent evt), Is.True);

            Assert.That((deleted, left), Is.EqualTo((3, 1)));
            Assert.That((evt.Raised, evt.Action, evt.Name, evt.Value), Is.EqualTo((true, LinksetData.ActionMultiDelete, "k_a,k_b,k_c", string.Empty)), "names joined by commas in key order, the value empty");
            Assert.That(d.ListKeys(0, 0), Is.EqualTo(new[] { "k_d", "keep" }));
            Assert.That(d.Cost, Is.EqualTo(3 + 1 + 32 + 4 + 1));
            Assert.That(LinksetData.TryRead(d.ToBytes(), out _), Is.EqualTo(LinksetStoreError.None));
            Assert.That(d.Read("keep"), Is.EqualTo("5"));
        }

        [Test]
        public void DeleteFoundWithOnlyProtectedMatchesAndAWrongPassPhraseDeletesNothingAndRaisesNothing()
        {
            LinksetData d = new LinksetData();
            WP(d, "p1", "1", "pw");
            WP(d, "p2", "2", "pw");

            Assert.That(d.TryDeleteFound(Pat("^p"), "wrong", out int deleted, out int left, out LinksetEvent evt), Is.True);
            Assert.That((deleted, left, evt.Raised), Is.EqualTo((0, 2, false)));
            Assert.That(d.TryDeleteFound(Pat("^p"), "", out deleted, out left, out evt), Is.True, "an empty pass phrase opens no protected pair");
            Assert.That((deleted, left, evt.Raised), Is.EqualTo((0, 2, false)));
            Assert.That(d.TryDeleteFound(Pat("zzz"), "", out deleted, out left, out evt), Is.True);
            Assert.That((deleted, left, evt.Raised), Is.EqualTo((0, 0, false)), "nothing matched");
            Assert.That(d.Count, Is.EqualTo(2));
        }

        [Test]
        public void DeleteFoundOfEverythingEmptiesTheStore()
        {
            LinksetData d = Names("a", "b");

            Assert.That(d.TryDeleteFound(Pat(".*"), "", out int deleted, out _, out LinksetEvent evt), Is.True);

            Assert.That(deleted, Is.EqualTo(2));
            Assert.That(evt.Name, Is.EqualTo("a,b"));
            Assert.That(d.IsEmpty, Is.True);
            Assert.That(d.ToBytes(), Is.Null);
        }

        // ---------------------------------------------------------------- copying and merging

        [Test]
        public void ACopyIsAStoreOfItsOwn()
        {
            LinksetData d = Names("a", "b");
            LinksetData copy = d.Copy();

            W(copy, "c", "v");
            W(d, "z", "v");

            Assert.That(d.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b", "z" }));
            Assert.That(copy.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b", "c" }));
        }

        [Test]
        public void MergingAddsTheOtherPairsInKeyOrderAndAClashKeepsTheRootsValue()
        {
            LinksetData root = new LinksetData();
            W(root, "a", "root-a");
            W(root, "m", "root-m");
            LinksetData other = new LinksetData();
            W(other, "a", "other-a");
            W(other, "b", "other-b");
            WP(other, "p", "secret", "pw");

            int dropped = root.Merge(other);

            Assert.That(dropped, Is.EqualTo(0));
            Assert.That(root.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b", "m", "p" }));
            Assert.That(root.Read("a"), Is.EqualTo("root-a"));
            Assert.That(root.Read("b"), Is.EqualTo("other-b"));
            Assert.That(root.ReadProtected("p", "pw"), Is.EqualTo("secret"), "a protected pair keeps its check");
            Assert.That(LinksetData.TryRead(root.ToBytes(), out _), Is.EqualTo(LinksetStoreError.None));
            Assert.That(other.Count, Is.EqualTo(3), "the other store is not changed");
        }

        [Test]
        public void MergingDropsPairsThatDoNotFitInKeyOrderAndStillTriesTheLaterOnes()
        {
            LinksetData root = new LinksetData();
            W(root, "root", new string('x', 131072 - 4 - 10));   // 10 bytes left
            LinksetData other = new LinksetData();
            W(other, "a", new string('y', 20));    // 21: dropped
            W(other, "b", new string('y', 5));     // 6: fits
            W(other, "c", new string('y', 5));     // 6: no longer fits (4 left)
            W(other, "d", "yy");                   // 3: fits

            int dropped = root.Merge(other);

            Assert.That(dropped, Is.EqualTo(2));
            Assert.That(root.ListKeys(0, 0), Is.EqualTo(new[] { "b", "d", "root" }));
            Assert.That(root.Available, Is.EqualTo(1));
        }

        [Test]
        public void MergingAnEmptyStoreOrIntoAnEmptyStoreIsPlain()
        {
            LinksetData empty = new LinksetData();
            LinksetData full = Names("a", "b");

            Assert.That(full.Merge(empty), Is.EqualTo(0));
            Assert.That(full.Count, Is.EqualTo(2));
            Assert.That(empty.Merge(full), Is.EqualTo(0));
            Assert.That(empty.ListKeys(0, 0), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(empty.Merge(empty), Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- no text anywhere

        [Test]
        public void TheStoreNeverShowsAValueOrAPassPhraseInAnException()
        {
            LinksetData d = new LinksetData();
            Assert.DoesNotThrow(() => d.Write(new string('n', 200000), new string('v', 10), out _));
            Assert.DoesNotThrow(() => d.WriteProtected("n", "v", null, out _));
            Assert.DoesNotThrow(() => d.Read(null));
            Assert.DoesNotThrow(() => d.ReadProtected("n", null));
            Assert.DoesNotThrow(() => d.Delete(null, out _));
            Assert.DoesNotThrow(() => d.DeleteProtected(null, null, out _));
            Assert.That(LinksetPattern.TryCreate(null, out _), Is.True, "no pattern is the empty pattern");
        }
    }
}
