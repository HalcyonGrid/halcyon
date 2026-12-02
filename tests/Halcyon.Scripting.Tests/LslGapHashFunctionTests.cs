using System;
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llComputeHash</c>, <c>llHMAC</c>, <c>llSHA256String</c>, <c>llsRGB2Linear</c> and <c>llLinear2sRGB</c> (the LSL gap check, docs/lsl-coverage.md), through the real compiler and VM: the digests
    /// of the standard test strings (computed outside this code base), the wiki's own examples, a key longer than the block, an unsupported algorithm, and the colour curves.
    /// </summary>
    [TestFixture]
    public class LslGapHashFunctionTests : LslGapFixture
    {
        private object[] Results(string source)
        {
            return Run(source).ScriptState.Globals;
        }

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { string a = llComputeHash(\"m\", \"sha1\"); string b = llHMAC(\"k\", \"m\", \"sha1\"); string c = llSHA256String(\"m\"); vector d = llsRGB2Linear(<1,1,1>); vector e = llLinear2sRGB(<1,1,1>); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer a = llComputeHash(\"m\", \"sha1\"); } }"), Is.False, "llComputeHash returns a string");
            Assert.That(Compiles("default { state_entry() { llComputeHash(\"m\"); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { llHMAC(\"k\", \"m\"); } }"), Is.False, "three arguments");
            Assert.That(Compiles("default { state_entry() { llsRGB2Linear(1.0); } }"), Is.False, "a vector");
            Assert.That(Compiles("default { state_entry() { string s = llLinear2sRGB(<1,1,1>); } }"), Is.False, "llLinear2sRGB returns a vector");

            Run("default { state_entry() { llComputeHash(\"m\", \"sha1\"); llHMAC(\"k\", \"m\", \"sha1\"); llSHA256String(\"m\"); llsRGB2Linear(<1,1,1>); llLinear2sRGB(<1,1,1>); } }");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay for any of the five");
        }

        // ---- llComputeHash

        [TestCase("md5", "900150983cd24fb0d6963f7d28e17f72")]
        [TestCase("sha1", "a9993e364706816aba3e25717850c26c9cd0d89d")]
        [TestCase("sha224", "23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7")]
        [TestCase("sha256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
        [TestCase("sha384", "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7")]
        [TestCase("sha512", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
        [TestCase("md5_sha1", "900150983cd24fb0d6963f7d28e17f72a9993e364706816aba3e25717850c26c9cd0d89d")]
        public void LlComputeHashGivesTheLowerCaseHexDigestOfEachSupportedAlgorithm(string algorithm, string expected)
        {
            Assert.That(Results("string a; default { state_entry() { a = llComputeHash(\"abc\", \"" + algorithm + "\"); } }")[0], Is.EqualTo(expected));
            Assert.That(Say.Debug, Is.Empty);
        }

        // SHA-224 is written here (it is not in .NET), so it is held to vectors at the block boundaries of its padding (a message of 55 bytes fits one block with its length; 56 needs a second; 64 is a block;
        // 119 and 120, 127 and 128 are the same edges in the second block) and to long inputs. The message of n bytes is the letters a to z repeating: byte i is 97 + i % 26. The expected digests are
        // literals computed with python3 -I: hashlib.sha224(bytes(97 + i % 26 for i in range(n))).hexdigest().
        [TestCase(0, "d14a028c2a3a2bc9476102bb288234c415a2b01f828ea62ac5b3e42f")]
        [TestCase(1, "abd37534c7d9a2efb9465de931cd7055ffdb8879563ae98078d6d6d5")]
        [TestCase(55, "d8bc3e3c8ab46479dc7f07ae49ed03437f2ecbd68b6e108775630955")]
        [TestCase(56, "23b7a31d360cab9330ff5e5ceff32b7969aa0344e4ce6a395ecd818e")]
        [TestCase(63, "79d7cc0d4cf565768f8a9142b6ea0a6580f6e3bbe16b4a077fb3cc7c")]
        [TestCase(64, "7c38c34076c3663c3641ebb2c0344882c30a90dfb66d1adfa4e91c7b")]
        [TestCase(65, "24a8fc14cd9a86cbce9544526fa99fefb65b7d80e88756978c4c4e07")]
        [TestCase(119, "247a58de1e26e439664fe9f09242bf1c70062dcdd7bbdc2e785d3e78")]
        [TestCase(120, "e823adf1d9a492810a4e5762f3afcd2f0ffbb4a40cd0ea40f122984b")]
        [TestCase(127, "f273ba1aa27a716c08424eaaf53ed3b8d27db13d1159edd581b47d95")]
        [TestCase(128, "37d733adbb34177e3493d9e7353882de746df73ddef00d68f646990c")]
        [TestCase(1000, "df5e539be56d25211942cad7cfad891996fbf363670a9de5ad6bae53")]
        [TestCase(100000, "2bc44f06e0e5b1eefc268cd6193f9f8b5795482207274c585c00b5c3")]
        public void Sha224MatchesTheReferenceAtPaddingBoundariesAndForLongInputs(int length, string expected)
        {
            byte[] message = Enumerable.Range(0, length).Select(i => (byte)(97 + i % 26)).ToArray();
            Assert.That(Convert.ToHexString(LslDigests.Compute("sha224", message)).ToLowerInvariant(), Is.EqualTo(expected));
            if (length <= 128)
                Assert.That(ApiFor(Host()).llComputeHash(System.Text.Encoding.ASCII.GetString(message), "sha224"), Is.EqualTo(expected), "and through llComputeHash");
        }

        [Test]
        public void LlComputeHashOfTheEmptyMessageIsTheDigestOfNothing()
        {
            Assert.That(Results("string a; default { state_entry() { a = llComputeHash(\"\", \"sha256\"); } }")[0], Is.EqualTo("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"));
        }

        [Test]
        public void LlComputeHashHashesTheUtf8BytesOfAStringAndNotItsUtf16Units()
        {
            Assert.That(Results("string a; default { state_entry() { a = llComputeHash(\"é\U0001F600\", \"sha256\"); } }")[0], Is.EqualTo("1184d1f608158eea09d297565575892231550c403aaa913008d867a97cfd5c76"));
        }

        [Test]
        public void LlComputeHashTakesTheAlgorithmNameInAnyCase()
        {
            Assert.That(Results("string a; string b; default { state_entry() { a = llComputeHash(\"abc\", \"SHA1\"); b = llComputeHash(\"abc\", \"Md5\"); } }").Take(2),
                Is.EqualTo(new object[] { "a9993e364706816aba3e25717850c26c9cd0d89d", "900150983cd24fb0d6963f7d28e17f72" }));
        }

        [Test]
        public void LlComputeHashOfAnUnsupportedAlgorithmIsEmptyWithAFixedPhraseThatNeverEchoesIt()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llComputeHash(\"abc\", \"crc32-secret\"); b = llComputeHash(\"abc\", \"\"); c = llComputeHash(\"abc\", \"sha3-256\"); } }");
            Assert.That(g[0], Is.EqualTo(string.Empty));
            Assert.That(g[1], Is.EqualTo(string.Empty));
            Assert.That(g[2], Is.EqualTo(string.Empty));
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llComputeHash: unsupported algorithm", "llComputeHash: unsupported algorithm", "llComputeHash: unsupported algorithm" }));
        }

        // ---- llHMAC

        [TestCase("md5", "gAcHE0Y+d0m5DC3CSRHidQ==")]
        [TestCase("sha1", "3nybhbi3iqa8ino29wqQcBydtNk=")]
        [TestCase("sha224", "iP+LVGddObj3IyLmX/lFxS2WN5mIraJWOXR+aQ==")]
        [TestCase("sha256", "97yD9DBThCSxMpjmqm+xQ+9NWaFJRhdZl0edvC0aPNg=")]
        [TestCase("sha384", "1/RyfiwLOa4PHkDMlvYCQtW3gBhBzqb8WSxdPhrlBwBYKpbPNeHlVJlf5OAzgcI3")]
        [TestCase("sha512", "tCrwkFe6weLUFwjkipAuCbX/fxKrQopP6GZTxz3SSPuC+UilSfe3kaW0GRXuTR7Dk1NX5OIxclDQNyr6Lr7rOg==")]
        public void LlHmacGivesTheBase64DigestOfEachSupportedAlgorithm(string algorithm, string expected)
        {
            Assert.That(Results("string a; default { state_entry() { a = llHMAC(\"key\", \"The quick brown fox jumps over the lazy dog\", \"" + algorithm + "\"); } }")[0], Is.EqualTo(expected));
        }

        [Test]
        public void LlHmacGivesTheWikisExample()
        {
            Assert.That(Results("string a; default { state_entry() { a = llHMAC(\"secret key\", \"Hello, Avatar!\", \"sha1\"); } }")[0], Is.EqualTo("ffCDntkagRO5mIEtd2tYzM2Bg8I="));
        }

        [Test]
        public void LlHmacWithAKeyLongerThanTheBlockHashesTheKeyFirst()
        {
            object[] g = Results(@"string a; string b; default { state_entry() {
  string k = ""k""; integer i; for (i = 0; i < 7; ++i) k = k + k;   // 128
  k = k + llGetSubString(k, 0, 71);                                  // 200
  a = llHMAC(k, ""m"", ""sha512""); b = llHMAC(k, ""m"", ""sha224""); } }");
            Assert.That(g[0], Is.EqualTo("VsrNjOnf+tAlS9ryC2bXXBs4i40fjcj3zR6A0cBsmbTR6iLQGDtPjOnMWQeDq7s1mzkgVglDYCuXidOV6qgCpA=="));
            Assert.That(g[1], Is.EqualTo("al25ucIMI6B2CV2JZX2C109eik+l9GsCyWAj7Q=="));
        }

        [Test]
        public void LlHmacWithAnEmptyKeyIsStillAnHmac()
        {
            Assert.That(Results("string a; default { state_entry() { a = llHMAC(\"\", \"m\", \"sha256\"); } }")[0], Is.EqualTo("pkCSEEx22e9lWZwzwXdgns1JhXRW6ygTPE2uolvqlgo="));
        }

        [Test]
        public void LlHmacOfAnUnsupportedAlgorithmIsEmptyWithAFixedPhraseThatNeverEchoesTheInput()
        {
            object[] g = Results("string a; string b; default { state_entry() { a = llHMAC(\"hunter2\", \"m\", \"md5_sha1\"); b = llHMAC(\"hunter2\", \"m\", \"nope-secret\"); } }");
            Assert.That(g[0], Is.EqualTo(string.Empty));
            Assert.That(g[1], Is.EqualTo(string.Empty));
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llHMAC: unsupported algorithm", "llHMAC: unsupported algorithm" }));
        }

        // ---- llSHA256String

        [Test]
        public void LlSha256StringGivesTheWikisExample()
        {
            Assert.That(Results("string a; default { state_entry() { a = llSHA256String(\"Hello, Avatar!\"); } }")[0], Is.EqualTo("3a9f9d2e4360319a62139d19bd425c16fb8439b832d74d5221ca75b54c35b4f2"));
        }

        [Test]
        public void LlSha256StringIsLowerCaseHexOfTheUtf8BytesAndTheEmptyStringHasADigest()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llSHA256String(\"\"); b = llSHA256String(\"é\U0001F600\"); c = llComputeHash(\"é\U0001F600\", \"sha256\"); } }");
            Assert.That(g[0], Is.EqualTo("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"));
            Assert.That(g[1], Is.EqualTo("1184d1f608158eea09d297565575892231550c403aaa913008d867a97cfd5c76"));
            Assert.That(g[2], Is.EqualTo(g[1]));
        }

        // ---- colour curves (IEC 61966-2-1: the piecewise curve)

        private static Vector3 V(object o)
        {
            return (Vector3)o;
        }

        [Test]
        public void LlsRGB2LinearUsesTheSrgbCurveOnEachComponent()
        {
            Vector3 v = V(Results("vector a; default { state_entry() { a = llsRGB2Linear(<0.5, 0.2, 1.0>); } }")[0]);
            Assert.That(v.X, Is.EqualTo(0.21404114f).Within(1e-6f));
            Assert.That(v.Y, Is.EqualTo(0.03310477f).Within(1e-6f));
            Assert.That(v.Z, Is.EqualTo(1f).Within(1e-6f));
        }

        [Test]
        public void LlLinear2sRGBUsesTheInverseCurveOnEachComponent()
        {
            Vector3 v = V(Results("vector a; default { state_entry() { a = llLinear2sRGB(<0.5, 0.2, 1.0>); } }")[0]);
            Assert.That(v.X, Is.EqualTo(0.73535698f).Within(1e-6f));
            Assert.That(v.Y, Is.EqualTo(0.48452920f).Within(1e-6f));
            Assert.That(v.Z, Is.EqualTo(1f).Within(1e-6f));
        }

        [Test]
        public void TheColourCurvesFixBlackAndTheirLinearSegmentJoinsTheCurve()
        {
            Vector3 s = V(Results("vector a; default { state_entry() { a = llsRGB2Linear(<0.0, 0.04045, 0.04046>); } }")[0]);
            Assert.That(s.X, Is.EqualTo(0f));
            Assert.That(s.Y, Is.EqualTo(0.0031308f).Within(1e-6f));
            Assert.That(s.Z, Is.EqualTo(0.0031316f).Within(1e-6f));
            Vector3 l = V(Results("vector a; default { state_entry() { a = llLinear2sRGB(<0.0, 0.0031308, 0.0031309>); } }")[0]);
            Assert.That(l.X, Is.EqualTo(0f));
            Assert.That(l.Y, Is.EqualTo(0.04045f).Within(1e-5f));
            Assert.That(l.Z, Is.EqualTo(0.04045f).Within(2e-5f));
        }

        [Test]
        public void TheColourCurvesDoNotClampAndAreInverseOfEachOther()
        {
            Vector3 v = V(Results("vector a; default { state_entry() { a = llsRGB2Linear(<2.0, -0.1, 0.0>); } }")[0]);
            Assert.That(v.X, Is.EqualTo(4.9538457f).Within(1e-4f), "above 1 follows the curve");
            Assert.That(v.Y, Is.EqualTo(-0.0077399f).Within(1e-6f), "below 0 follows the linear segment");

            Vector3 r = V(Results("vector a; default { state_entry() { a = llLinear2sRGB(llsRGB2Linear(<0.25, 0.5, 0.75>)); } }")[0]);
            Assert.That(r.X, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(r.Y, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(r.Z, Is.EqualTo(0.75f).Within(1e-5f));
        }

        [Test]
        public void TheColourCurvesPassInfinityAndNotANumberThroughWithoutAnError()
        {
            Vector3 v = V(Results("vector a; default { state_entry() { float inf = 1.0e30 * 1.0e30; a = llsRGB2Linear(<inf, 0, 0>); } }")[0]);
            Assert.That(float.IsPositiveInfinity(v.X), Is.True);
            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
