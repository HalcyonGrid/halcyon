using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// iwStringCodec "aes" (the CBC format) and "aes-key" as recorded in Fixtures/iwstringcodec-aes-v1.txt,
    /// the output of the code as it stood before ADR scripting/0002. The expected decryption of every line is
    /// the original plaintext, so the decryption test is red for every line the .NET 11 decryption truncated
    /// (CryptoStream.Read returns the last block late); that is the bug of the ADR's item 5, kept on record
    /// until the old-format decryption is replaced.
    /// </summary>
    [TestFixture]
    public class IwStringCodecAesV1Tests
    {
        private const string Fixture = "iwstringcodec-aes-v1.txt";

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

        private sealed class AesLine
        {
            public string Id, Str, DecryptsTo, Key, KeyCodec, Vector, OutputCodec, InputCodec, Ciphertext;

            public static AesLine From(string[] c)
            {
                return new AesLine
                {
                    Id = c[1], Str = c[2], DecryptsTo = c[3] == "=" ? c[2] : c[3], Key = c[4], KeyCodec = c[5],
                    Vector = c[6], OutputCodec = c[7], InputCodec = c[8], Ciphertext = c[9],
                };
            }

            public string[] Params(bool encrypting)
            {
                var p = new List<string> { "key", Key, "vector", Vector, "key codec", KeyCodec, "output codec", OutputCodec };
                if (encrypting && InputCodec != "-")
                {
                    p.Add("input codec");
                    p.Add(InputCodec);
                }
                return p.ToArray();
            }

            public byte[] VectorBytes() => Convert.FromHexString(Vector.Replace("-", ""));
        }

        public static IEnumerable<TestCaseData> AesLines()
        {
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
                if (c[0] == "aes")
                    yield return new TestCaseData((object)c).SetName("aes " + c[1]);
        }

        public static IEnumerable<TestCaseData> KeyLines()
        {
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
                if (c[0] == "key")
                    yield return new TestCaseData((object)c).SetName("aes-key " + c[1]);
        }

        // The fixture is true to the standard: a library that knows nothing of CodecUtil makes the same ciphertext
        // from the same bytes and reads it back to the original text.
        [TestCaseSource(nameof(AesLines))]
        public void FixtureIsStandardAesCbc(string[] columns)
        {
            AesLine line = AesLine.From(columns);
            byte[] key = h.Decode(line.Key, line.KeyCodec);
            byte[] plain = line.InputCodec == "-" ? Encoding.Unicode.GetBytes(line.Str) : h.Decode(line.Str, line.InputCodec);
            using Aes aes = Aes.Create();
            aes.Key = key;

            byte[] expected = aes.EncryptCbc(plain, line.VectorBytes(), PaddingMode.PKCS7);
            Assert.That(h.Decode(line.Ciphertext, line.OutputCodec), Is.EqualTo(expected));
            Assert.That(Encoding.Unicode.GetString(aes.DecryptCbc(expected, line.VectorBytes(), PaddingMode.PKCS7)), Is.EqualTo(line.DecryptsTo));
        }

        [TestCaseSource(nameof(KeyLines))]
        public void KeyFixtureIsStandardPbkdf2(string[] c)
        {
            int rounds = c[4] == "-" ? 8 : int.Parse(c[4]);
            byte[] expected = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(c[2]), Encoding.UTF8.GetBytes(c[3]), rounds, HashAlgorithmName.SHA1, 32);
            Assert.That(h.Decode(c[6], c[5] == "-" ? "base16" : c[5]), Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(KeyLines))]
        public void AesKeyDerivesTheRecordedKey(string[] c)
        {
            var p = new List<string> { "salt", c[3] };
            if (c[4] != "-") { p.Add("rounds"); p.Add(c[4]); }
            if (c[5] != "-") { p.Add("output codec"); p.Add(c[5]); }
            Assert.That(h.Call(c[2], "aes-key", 1, p.ToArray()), Is.EqualTo(c[6]));
        }

        // Encryption is unchanged and byte for byte what the fixture holds.
        [TestCaseSource(nameof(AesLines))]
        public void EncryptReproducesTheFixture(string[] columns)
        {
            AesLine line = AesLine.From(columns);
            Assert.That(h.Call(line.Str, "aes", 1, line.Params(true)), Is.EqualTo(line.Ciphertext));
        }

        // Red on purpose for every line whose plaintext does not end on a block boundary of the truncating
        // decryption (see the class comment): it returns a prefix of the plaintext.
        [TestCaseSource(nameof(AesLines))]
        public void DecryptReturnsTheOriginalPlaintext(string[] columns)
        {
            AesLine line = AesLine.From(columns);
            string[] p = line.Params(false);
            Assert.That(h.Call(line.Ciphertext, "aes", 0, p), Is.EqualTo(line.DecryptsTo));
        }
    }
}
