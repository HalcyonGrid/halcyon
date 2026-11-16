using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// The old (CBC) format of iwStringCodec "aes" after ADR scripting/0002: read when the call passes its "vector" (with the
    /// decryption that checks padding and returns everything), written only with "mode", "cbc"; and the notice to the owner
    /// when it was read.
    /// </summary>
    [TestFixture]
    public class IwStringCodecAesLegacyTests
    {
        private const string Fixture = "iwstringcodec-aes-v1.txt";
        private const string Key32 = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
        private const string Vector = "a0a1a2a3a4a5a6a7a8a9aaabacadaeaf";

        private IwStringCodecHarness h;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            h = new IwStringCodecHarness(9004);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            h.Dispose();
        }

        private DateTime clock;

        [SetUp]
        public void SetUp()
        {
            h.ClearMessages();
            clock = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
            // a fresh script each time, so the hourly limit starts over
            h.NewApi();
            h.Api.UtcNow = () => clock;
        }

        public static IEnumerable<TestCaseData> AesLines()
        {
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
                if (c[0] == "aes")
                    yield return new TestCaseData((object)c).SetName("aes " + c[1]);
        }

        private static string[] Params(string[] c, bool encrypting, bool withVector = true)
        {
            var p = new List<string> { "key", c[4], "key codec", c[5], "output codec", c[7] };
            if (withVector) { p.Add("vector"); p.Add(c[6]); }
            if (encrypting && c[8] != "-") { p.Add("input codec"); p.Add(c[8]); }
            return p.ToArray();
        }

        private static string Plain(string[] c) => c[3] == "=" ? c[2] : c[3];

        // ---- "mode", "cbc": the old output, byte for byte -------------------------------------------------------------

        [TestCaseSource(nameof(AesLines))]
        public void ModeCbcEncryptsAsTheOldCodeDid(string[] c)
        {
            Assert.That(h.Call(c[2], "aes", 1, Params(c, true).Append("mode").Append("cbc").ToArray()), Is.EqualTo(c[9]));
            Assert.That(h.DebugMessages, Is.Empty);
        }

        [TestCaseSource(nameof(AesLines))]
        public void ModeCbcIsCaseInsensitiveAndAcceptedOnDecrypt(string[] c)
        {
            Assert.That(h.Call(c[2], "aes", 1, Params(c, true).Append("mode").Append("CBC").ToArray()), Is.EqualTo(c[9]));
            Assert.That(h.Call(c[9], "aes", 0, Params(c, false).Append("mode").Append("cbc").ToArray()), Is.EqualTo(Plain(c)));
        }

        // ---- decryption of everything the released versions wrote ----------------------------------------------------

        [TestCaseSource(nameof(AesLines))]
        public void OldCiphertextDecryptsToItsPlaintextWithAVector(string[] c)
        {
            Assert.That(h.Call(c[9], "aes", 0, Params(c, false)), Is.EqualTo(Plain(c)));
        }

        [TestCaseSource(nameof(AesLines))]
        public void OldCiphertextIsNotReadWithoutAVector(string[] c)
        {
            Assert.That(h.Call(c[9], "aes", 0, Params(c, false, withVector: false)), Is.EqualTo(""));
            Assert.That(h.DebugMessages, Is.Empty);
        }

        [Test]
        public void AnInputCodecReadsOldCiphertextInThatCodec()
        {
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
            {
                if (c[0] != "aes" || c[8] == "-")
                    continue;
                // the ciphertext in the codec the plaintext came in, the output codec left at its default
                string inCodec = c[8];
                string ciphertext = h.Encode(h.Decode(c[9], c[7]), inCodec);
                Assert.That(h.Call(ciphertext, "aes", 0, "key", c[4], "key codec", c[5], "vector", c[6], "input codec", inCodec), Is.EqualTo(Plain(c)), c[1]);
            }
        }

        // The fixture ciphertext with the key and vector of the line, but tampered so that the padding is wrong: the
        // independent CBC code says what that decrypts to (nothing, or by chance text) and the call must agree.
        [TestCaseSource(nameof(AesLines))]
        public void WrongPaddingAndWrongKeysAgreeWithTheStandardLibrary(string[] c)
        {
            byte[] key = h.Decode(c[4], c[5]);
            byte[] iv = Convert.FromHexString(c[6].Replace("-", ""));
            byte[] ct = h.Decode(c[9], c[7]);

            var variants = new List<(string Name, byte[] Key, byte[] Ct)>();
            byte[] lastBlockTampered = (byte[])ct.Clone();
            lastBlockTampered[lastBlockTampered.Length - 1] ^= 0x5A;
            variants.Add(("last byte", key, lastBlockTampered));
            byte[] previousBlockTampered = (byte[])ct.Clone();
            if (ct.Length >= 32) { previousBlockTampered[ct.Length - 17] ^= 0x01; variants.Add(("previous block", key, previousBlockTampered)); }
            variants.Add(("cut by a block", key, ct.Length > 16 ? ct.Take(ct.Length - 16).ToArray() : ct));
            variants.Add(("cut by a byte", key, ct.Take(ct.Length - 1).ToArray()));
            variants.Add(("extended by a byte", key, ct.Append((byte)0).ToArray()));
            byte[] otherKey = (byte[])key.Clone(); otherKey[0] ^= 0x80;
            variants.Add(("wrong key", otherKey, ct));

            foreach (var v in variants)
            {
                string expected = "";
                if (v.Ct.Length > 0 && v.Ct.Length % 16 == 0)
                {
                    try
                    {
                        using Aes aes = Aes.Create();
                        aes.Key = v.Key;
                        byte[] plain = aes.DecryptCbc(v.Ct, iv, PaddingMode.PKCS7);
                        expected = Encoding.Unicode.GetString(plain);
                    }
                    catch (CryptographicException) { }
                }
                var p = new List<string> { "key", h.Encode(v.Key, c[5]), "key codec", c[5], "output codec", c[7], "vector", c[6] };
                Assert.That(h.Call(h.Encode(v.Ct, c[7]), "aes", 0, p.ToArray()), Is.EqualTo(expected), c[1] + " " + v.Name);
            }
        }

        [Test]
        public void ABadPaddingGivesEmpty()
        {
            byte[] key = Convert.FromHexString(Key32);
            byte[] iv = Convert.FromHexString(Vector);
            // blocks whose last bytes are not valid PKCS7 padding, made with the raw cipher
            var bad = new List<byte[]>();
            foreach (byte last in new byte[] { 0, 17, 255 })
            {
                byte[] block = Enumerable.Repeat((byte)'a', 16).ToArray();
                block[15] = last;
                bad.Add(block);
            }
            byte[] inconsistent = Enumerable.Repeat((byte)'a', 16).ToArray();
            inconsistent[15] = 3; inconsistent[14] = 3; inconsistent[13] = 2; // claims 3 bytes of padding, 2 of them are not
            bad.Add(inconsistent);
            using Aes aes = Aes.Create();
            aes.Key = key;
            foreach (byte[] block in bad)
            {
                byte[] ct = aes.EncryptCbc(block, iv, PaddingMode.None);
                Assert.That(h.Call(Convert.ToBase64String(ct), "aes", 0, "key", Key32, "vector", Vector, "output codec", "base64"), Is.EqualTo(""), Convert.ToHexString(block));
            }
            Assert.That(h.DebugMessages, Is.Empty, "a failed decryption says nothing");
        }

        [Test]
        public void ADifferentSuffixOrNoneWithAVectorFindsNothing()
        {
            // what the old path makes of a version 2 body; reserved version suffixes never get that far. A version 2 body is
            // 24 + length + 16 bytes of UTF-8, which is a whole number of blocks (and then old-format as far as anyone can
            // tell, valid padding about once in 256 under a random N) when the length is 8 mod 16. "hi there!" is 9 bytes:
            // 49 bytes, never valid CBC, so this test cannot pass or fail by chance.
            string text = h.Call("hi there!", "aes", 1, "key", Key32, "output codec", "base64");
            Assert.That(text, Does.EndWith(":HAL2").Using(StringComparison.Ordinal));
            string body = text.Substring(0, text.Length - 5);
            Assert.That(Convert.FromBase64String(body).Length % 16, Is.Not.EqualTo(0));
            foreach (string suffix in new[] { ":HAL3", ":HAL1", ":HAL22", ":hal2", ":Hal2", "", "HAL2" })
                Assert.That(h.Call(body + suffix, "aes", 0, "key", Key32, "output codec", "base64", "vector", Vector), Is.EqualTo(""), "'" + suffix + "'");
            // and a body that is a whole number of blocks, which is old-format as far as anyone can tell: it is read, and fails on its padding
            Assert.That(h.Call(Convert.ToBase64String(new byte[32]), "aes", 0, "key", Key32, "output codec", "base64", "vector", Vector), Is.EqualTo(""));
            Assert.That(h.DebugMessages, Is.Empty);
        }

        [Test]
        public void NoOldFormatOutputContainsAColonSoNoneEndsInTheVersionMarker()
        {
            // The marker ":HAL2" needs a colon, which is in none of the alphabets the old encoders write (base16, uuid, base64,
            // base64-safe, base4096), so old text cannot be mistaken for version 2: the recorded ciphertexts, ...
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
                if (c[0] == "aes")
                    Assert.That(c[9], Does.Not.Contain(":"), "fixture line " + number);
            // ... and every encoder over a lot of bytes: all lengths to 70, all single-byte values, and random buffers
            var random = new Random(20261116);
            var buffers = new List<byte[]>();
            for (int length = 0; length <= 70; length++)
                buffers.Add(Enumerable.Range(0, length).Select(i => (byte)random.Next(256)).ToArray());
            for (int value = 0; value < 256; value++)
                buffers.Add(new[] { (byte)value, (byte)value, (byte)value });
            for (int i = 0; i < 300; i++)
                buffers.Add(Enumerable.Range(0, 1 + random.Next(300)).Select(_ => (byte)random.Next(256)).ToArray());
            foreach (string codec in new[] { "base16", "uuid", "base64", "base64-safe", "base4096" })
                foreach (byte[] buffer in buffers)
                    Assert.That(h.Encode(buffer, codec), Does.Not.Contain(":"), codec);
            // the same through the old format's own writer
            foreach (string codec in new[] { "base16", "uuid", "base64", "base64-safe", "base4096" })
                for (int length = 1; length <= 40; length++)
                    Assert.That(h.Call(new string('x', length), "aes", 1, "key", Key32, "vector", Vector, "mode", "cbc", "output codec", codec), Does.Not.Contain(":"), codec);
        }

        [Test]
        public void ADecryptionThatGoesOnWithAVectorStillReadsVersion2()
        {
            string sealedText = h.Call("new text", "aes", 1, "key", Key32, "vector", Vector);
            Assert.That(h.Call(sealedText, "aes", 0, "key", Key32, "vector", Vector), Is.EqualTo("new text"));
            Assert.That(h.DebugMessages, Is.Empty, "no notice: version 2 is what is wanted");
        }

        // ---- "mode" mistakes -------------------------------------------------------------------------------------------

        [Test]
        public void ModeMistakesReportAndReturnEmpty()
        {
            foreach (var parameters in new[]
            {
                new[] { "key", Key32, "mode", "gcm" },
                new[] { "key", Key32, "mode", "ecb", "vector", Vector },
                new[] { "key", Key32, "mode", "cbc" }, // cbc needs the vector it uses
                new[] { "key", Key32, "mode", "cbc", "vector", "a0a1" },
            })
            {
                h.ClearMessages();
                Assert.That(h.Call("some text", "aes", 1, parameters), Is.EqualTo(""), string.Join(",", parameters));
                Assert.That(h.DebugMessages, Has.Count.EqualTo(1), string.Join(",", parameters));
                Assert.That(h.DebugMessages[0].Text, Does.StartWith("LSL Runtime Error: "));
            }
        }

        // ---- the owner's notice ----------------------------------------------------------------------------------------

        private string[] OneOldLine() =>
            IwStringCodecFixtureFile.Lines(Fixture).First(l => l.Columns[0] == "aes" && l.Columns[1] == "len5-base64").Columns;

        [Test]
        public void ReadingOldCiphertextTellsTheOwnerAndOnlyTheOwner()
        {
            string[] c = OneOldLine();
            Assert.That(h.Call(c[9], "aes", 0, Params(c, false)), Is.EqualTo(Plain(c)));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(1));
            Assert.That(h.DebugMessages[0].To, Is.EqualTo(IwStringCodecHarness.Owner));
            string text = h.DebugMessages[0].Text;
            Assert.That(text, Does.Contain("HAL2").And.Contain("vector"));
            // nothing secret in it
            foreach (string secret in new[] { c[4], c[6], c[9], Plain(c), Convert.ToHexString(h.Decode(c[4], c[5])), Convert.ToBase64String(h.Decode(c[4], c[5])) })
                Assert.That(text, Does.Not.Contain(secret), secret);
        }

        [Test]
        public void TheNoticeComesOncePerHourPerScript()
        {
            string[] c = OneOldLine();
            for (int i = 0; i < 5; i++)
                Assert.That(h.Call(c[9], "aes", 0, Params(c, false)), Is.EqualTo(Plain(c)));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(1));

            clock = clock.AddMinutes(59).AddSeconds(59);
            h.Call(c[9], "aes", 0, Params(c, false));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(1), "still inside the hour");

            clock = clock.AddSeconds(1);
            h.Call(c[9], "aes", 0, Params(c, false));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(2), "an hour after the first");
            h.Call(c[9], "aes", 0, Params(c, false));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(2));
        }

        [Test]
        public void ADifferentScriptHasItsOwnHour()
        {
            string[] c = OneOldLine();
            h.Call(c[9], "aes", 0, Params(c, false));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(1));
            h.NewApi();
            h.Api.UtcNow = () => clock;
            h.Call(c[9], "aes", 0, Params(c, false));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(2));
        }

        [Test]
        public void NoNoticeUnlessOldCiphertextWasActuallyRead()
        {
            string[] c = OneOldLine();
            // fails (wrong key), no vector, version 2, mode cbc encrypt, someone else's text
            byte[] other = h.Decode(c[4], c[5]); other[0] ^= 1;
            h.Call(c[9], "aes", 0, "key", Convert.ToHexString(other), "vector", c[6], "output codec", c[7]);
            h.Call(c[9], "aes", 0, Params(c, false, withVector: false));
            h.Call(h.Call("x", "aes", 1, "key", c[4], "key codec", c[5]), "aes", 0, "key", c[4], "key codec", c[5]);
            h.Call(c[2], "aes", 1, Params(c, true).Append("mode").Append("cbc").ToArray());
            h.Call("not a ciphertext", "aes", 0, "key", c[4], "vector", c[6]);
            h.Call("abc:HAL3", "aes", 0, "key", c[4], "vector", c[6]);
            Assert.That(h.DebugMessages, Is.Empty);
        }
    }
}
