using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// iwStringCodec "aes" as ADR scripting/0002 defines it: AES-256-GCM with a per-message key, ":HAL2" suffix as the version marker, UTF-8 plaintext.
    /// Known answers come from Fixtures/iwstringcodec-aes-v2.txt (computed by an independent Python implementation).
    /// Data that fails returns "" and says nothing; a mistake in the call returns "" and says so on the debug channel;
    /// neither stops the script (an exception out of iwStringCodec would).
    /// </summary>
    [TestFixture]
    public class IwStringCodecAesV2Tests
    {
        private const string Fixture = "iwstringcodec-aes-v2.txt";
        private const string Key32 = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
        private const string Key24 = "101112131415161718191a1b1c1d1e1f2021222324252627";
        private const string Key16 = "202122232425262728292a2b2c2d2e2f";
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

        [SetUp]
        public void SetUp()
        {
            h.ClearMessages();
        }

        // The version 2 text is the body in the output codec, then the literal ASCII ":HAL2" (ADR scripting/0002, amendment).
        private const string Marker = ":HAL2";
        private static string Seal(string body) => body + Marker;
        private static string Body(string text)
        {
            Assert.That(text, Does.EndWith(Marker).Using(StringComparison.Ordinal));
            return text.Substring(0, text.Length - Marker.Length);
        }

        private string Encrypt(string text, params string[] extra) =>
            h.Call(text, "aes", 1, new[] { "key", Key32 }.Concat(extra).ToArray());

        private string Decrypt(string text, params string[] extra) =>
            h.Call(text, "aes", 0, new[] { "key", Key32 }.Concat(extra).ToArray());

        private static string Pangram(int n)
        {
            const string unit = "The quick brown fox jumps over the lazy dog. 0123456789 ";
            var sb = new StringBuilder();
            while (sb.Length < n) sb.Append(unit);
            return sb.ToString(0, n);
        }

        private void AssertSilent()
        {
            Assert.That(h.DebugMessages, Is.Empty, "a data failure says nothing");
        }

        private void AssertOneError(string result)
        {
            Assert.That(result, Is.EqualTo(""));
            Assert.That(h.DebugMessages, Has.Count.EqualTo(1));
            Assert.That(h.DebugMessages[0].Text, Does.StartWith("LSL Runtime Error: "));
            Assert.That(h.DebugMessages[0].To, Is.EqualTo(IwStringCodecHarness.Owner), "only the owner hears it");
        }

        // ---- known answers --------------------------------------------------------------------------------------------

        public static IEnumerable<TestCaseData> KnownAnswerLines()
        {
            foreach (var (number, c) in IwStringCodecFixtureFile.Lines(Fixture))
                if (c[0] == "v2")
                    yield return new TestCaseData((object)c).SetName("v2 " + c[1]);
        }

        [TestCaseSource(nameof(KnownAnswerLines))]
        public void EncryptsToTheKnownAnswer(string[] c)
        {
            byte[] sealedBytes = IwAesV2.Encrypt(Convert.FromHexString(c[5]), Convert.FromHexString(c[2]), Encoding.UTF8.GetBytes(c[4]), Convert.FromHexString(c[3]));
            Assert.That(Convert.ToHexString(sealedBytes).ToLowerInvariant(), Is.EqualTo(c[6]));
            Assert.That(Convert.ToBase64String(sealedBytes), Is.EqualTo(c[7]));
        }

        [TestCaseSource(nameof(KnownAnswerLines))]
        public void DecryptsTheKnownAnswerInEveryCodec(string[] c)
        {
            string expected = Encoding.UTF8.GetString(Convert.FromHexString(c[5]));
            byte[] sealedBytes = Convert.FromHexString(c[6]);
            foreach (string codec in new[] { "base16", "base64", "base64-safe", "base4096", "uuid" })
            {
                // base64 and base4096 texts come from the fixture (the script's own implementations), the others from the codec
                string body = codec == "base64" ? c[7] : codec == "base4096" ? c[8] : h.Encode(sealedBytes, codec);
                string text = Seal(body);
                Assert.That(h.Call(text, "aes", 0, "key", c[2], "output codec", codec, "context", c[4]), Is.EqualTo(expected), codec);
            }
            AssertSilent();
        }

        [Test]
        public void TheWorkedExampleOfTheDocumentIsTheFixtureLine()
        {
            string doc = System.IO.File.ReadAllText(System.IO.Path.Combine(IwStringCodecFixtureFile.RepositoryRoot(), "docs/lsl-string-codec.md"), Encoding.UTF8);
            string[] c = IwStringCodecFixtureFile.Lines(Fixture).First(l => l.Columns[1] == "worked-example").Columns;
            Assert.That(doc, Does.Contain("| the text | `" + c[7] + ":HAL2` |"));
            Assert.That(doc, Does.Contain("`" + c[6] + "`"));
            Assert.That(h.Call(Encoding.UTF8.GetString(Convert.FromHexString(c[5])), "aes", 0, "key", c[2], "output codec", "base64"), Is.EqualTo(""), "no marker, no vector");
            Assert.That(h.Call(c[7] + ":HAL2", "aes", 0, "key", c[2], "output codec", "base64"), Is.EqualTo("Hello, world! Same plaintext."));
        }

        [TestCaseSource(nameof(KnownAnswerLines))]
        public void TheCodecsWriteTheFixtureTextForTheKnownAnswer(string[] c)
        {
            // the base4096 text of the fixture is the script's implementation of the codec's definition: the encoder agrees with it
            byte[] sealedBytes = Convert.FromHexString(c[6]);
            Assert.That(h.Encode(sealedBytes, "base4096"), Is.EqualTo(c[8]));
            Assert.That(h.Encode(sealedBytes, "base64"), Is.EqualTo(c[7]));
            Assert.That(h.Decode(c[8], "base4096"), Is.EqualTo(sealedBytes));
        }

        [TestCaseSource(nameof(KnownAnswerLines))]
        public void TheKnownAnswerIsRefusedUnderAnotherContext(string[] c)
        {
            string text = Seal(c[7]);
            Assert.That(h.Call(text, "aes", 0, "key", c[2], "output codec", "base64", "context", c[4] + "x"), Is.EqualTo(""));
            if (c[4].Length > 0)
                Assert.That(h.Call(text, "aes", 0, "key", c[2], "output codec", "base64"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void OutputStartsWithThePrefixAndCarriesFortyBytesMore()
        {
            // the compatibility statement: 5 characters 16 -> 45 bytes, 100 characters 208 -> 140
            Assert.That(Convert.FromBase64String(Body(Encrypt(Pangram(5), "output codec", "base64"))), Has.Length.EqualTo(45));
            Assert.That(Convert.FromBase64String(Body(Encrypt(Pangram(100), "output codec", "base64"))), Has.Length.EqualTo(140));
            Assert.That(Encrypt("x"), Does.EndWith(":HAL2").Using(StringComparison.Ordinal));
            Assert.That(Encrypt("x", "output codec", "base16"), Does.EndWith(":HAL2").Using(StringComparison.Ordinal).And.Length.EqualTo(5 + 2 * 41));
        }

        // ---- round trips -----------------------------------------------------------------------------------------------

        [Test]
        public void EveryLengthFrom1To2000RoundTrips()
        {
            for (int n = 1; n <= 2000; n++)
            {
                string text = Pangram(n);
                string sealedText = Encrypt(text, "output codec", "base64");
                Assert.That(Decrypt(sealedText, "output codec", "base64"), Is.EqualTo(text), "length " + n);
            }
            AssertSilent();
        }

        [Test]
        public void RoundTripsInEveryOutputCodecAndKeyLength()
        {
            string text = "Hi \U0001F600 ☃ café " + Pangram(30);
            var keys = new[] { (Key16, "base16"), (Key24, "base16"), (Key32, "base16"), (h.Encode(Convert.FromHexString(Key32), "base64"), "base64"), (h.Encode(Convert.FromHexString(Key16), "uuid"), "uuid") };
            foreach (var (key, keyCodec) in keys)
                foreach (string codec in new[] { "base16", "uuid", "base64", "base64-safe", "base4096" })
                    foreach (string context in new[] { null, "purse", "café \U0001F600" })
                    {
                        var p = new List<string> { "key", key, "key codec", keyCodec, "output codec", codec };
                        if (context != null) { p.Add("context"); p.Add(context); }
                        string sealedText = h.Call(text, "aes", 1, p.ToArray());
                        Assert.That(sealedText, Does.EndWith(":HAL2").Using(StringComparison.Ordinal), codec);
                        Assert.That(h.Call(sealedText, "aes", 0, p.ToArray()), Is.EqualTo(text), keyCodec + " " + codec + " " + context);
                    }
            AssertSilent();
        }

        [Test]
        public void RoundTripsWithAnInputCodec()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("Bytes read through an input codec ☃ \U0001F600");
            foreach (string ic in new[] { "base16", "base64", "base64-safe", "base4096" })
            {
                string sealedText = Encrypt(h.Encode(bytes, ic), "input codec", ic);
                Assert.That(sealedText, Does.EndWith(":HAL2").Using(StringComparison.Ordinal));
                Assert.That(Decrypt(sealedText), Is.EqualTo(Encoding.UTF8.GetString(bytes)), ic);
                // the input codec does not apply to a version 2 text, which carries its own marker
                Assert.That(Decrypt(sealedText, "input codec", ic), Is.EqualTo(Encoding.UTF8.GetString(bytes)), ic);
            }
            AssertSilent();
        }

        [Test]
        public void TwoEncryptionsOfTheSameTextDiffer()
        {
            string a = Encrypt("same text"), b = Encrypt("same text");
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(Decrypt(a), Is.EqualTo("same text"));
            Assert.That(Decrypt(b), Is.EqualTo("same text"));
        }

        [Test]
        public void TheVectorIsValidatedButNotUsed()
        {
            string withVector = Encrypt("hello", "vector", Vector);
            Assert.That(withVector, Does.EndWith(":HAL2").Using(StringComparison.Ordinal));
            Assert.That(Decrypt(withVector), Is.EqualTo("hello"), "no vector to decrypt");
            Assert.That(Decrypt(withVector, "vector", "b0b1b2b3-b4b5-b6b7-b8b9-babbbcbdbebf"), Is.EqualTo("hello"), "another vector, as a UUID");
            AssertSilent();
        }

        [Test]
        public void LoneSurrogatesComeBackAsReplacementCharacters()
        {
            Assert.That(Decrypt(Encrypt("ab\uD800cd")), Is.EqualTo("ab�cd"));
            Assert.That(Decrypt(Encrypt("x\uDC00y")), Is.EqualTo("x�y"));
            Assert.That(Decrypt(Encrypt("\uD83D")), Is.EqualTo("�"));
            Assert.That(Decrypt(Encrypt("a", "context", "k\uD800")), Is.Empty, "a context is its UTF-8 too: the replaced text is not the same context as a plain one");
            Assert.That(Decrypt(Encrypt("a", "context", "k\uD800"), "context", "k�"), Is.EqualTo("a"));
            AssertSilent();
        }

        [Test]
        public void EmptyInIsEmptyOut()
        {
            Assert.That(Encrypt(""), Is.EqualTo(""));
            Assert.That(Decrypt(""), Is.EqualTo(""));
            // and before any check of the parameters, as it always was
            Assert.That(h.Call("", "aes", 1), Is.EqualTo(""));
            Assert.That(h.Call("", "aes", 0, "key", "zz"), Is.EqualTo(""));
            // an input codec that reads to nothing encrypts nothing, so a non-empty result is never an empty plaintext
            Assert.That(Encrypt("----", "input codec", "uuid"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void Base4096OutputHasNoNulAndNoSurrogates()
        {
            for (int n = 1; n <= 300; n++)
            {
                string sealedText = Encrypt(Pangram(n));
                Assert.That(sealedText.Any(ch => ch == '\0' || char.IsSurrogate(ch)), Is.False, "length " + n);
            }
        }

        // ---- tampering: every one returns "", says nothing, throws nothing ---------------------------------------------

        // the codecs a ciphertext can be written in; the authentication is of the bytes, so each is tried the same way
        private static readonly string[] Codecs = { "base64", "base64-safe", "base16", "uuid", "base4096" };

        [Test]
        public void EveryBitOfNonceCiphertextAndTagIsAuthenticated()
        {
            byte[] sealedBytes = h.Decode(Body(Encrypt("hi there", "output codec", "base64")), "base64");
            Assert.That(sealedBytes, Has.Length.EqualTo(24 + 8 + 16));
            foreach (string codec in Codecs)
            {
                Assert.That(Decrypt(Seal(h.Encode(sealedBytes, codec)), "output codec", codec), Is.EqualTo("hi there"), codec);
                for (int bit = 0; bit < sealedBytes.Length * 8; bit++)
                {
                    byte[] copy = (byte[])sealedBytes.Clone();
                    copy[bit / 8] ^= (byte)(1 << (bit % 8));
                    Assert.That(Decrypt(Seal(h.Encode(copy, codec)), "output codec", codec), Is.EqualTo(""), codec + " bit " + bit);
                }
            }
            AssertSilent();
        }

        [Test]
        public void TruncationAndExtensionAreRefused()
        {
            byte[] sealedBytes = h.Decode(Body(Encrypt("hi there", "output codec", "base64")), "base64");
            foreach (string codec in Codecs)
            {
                for (int length = 0; length < sealedBytes.Length; length++)
                    Assert.That(Decrypt(Seal(h.Encode(sealedBytes.Take(length).ToArray(), codec)), "output codec", codec), Is.EqualTo(""), codec + " length " + length);
                foreach (byte extra in new byte[] { 0, 1, 255 })
                    Assert.That(Decrypt(Seal(h.Encode(sealedBytes.Append(extra).ToArray(), codec)), "output codec", codec), Is.EqualTo(""), codec);
                Assert.That(Decrypt(Seal(h.Encode(sealedBytes.Concat(sealedBytes).ToArray(), codec)), "output codec", codec), Is.EqualTo(""), codec);
            }
            AssertSilent();
        }

        [Test]
        public void TheTextOfACiphertextHasOneSpelling()
        {
            string sealedText = Body(Encrypt("hi there", "output codec", "base16"));
            Assert.That(Decrypt(Seal(sealedText), "output codec", "base16"), Is.EqualTo("hi there"));
            // the writer writes lower case, so that is the one spelling: a changed letter case is not a second valid text for
            // the same ciphertext (a script that keeps the texts it has seen, as replay protection, would be fooled)
            Assert.That(sealedText, Is.EqualTo(sealedText.ToLowerInvariant()), "what the writer writes");
            Assert.That(Decrypt(Seal(sealedText.ToUpperInvariant()), "output codec", "base16"), Is.EqualTo(""), "upper case");
            int letter = sealedText.IndexOfAny("abcdef".ToCharArray());
            Assert.That(letter, Is.GreaterThanOrEqualTo(0));
            Assert.That(Decrypt(Seal(sealedText.Substring(0, letter) + char.ToUpperInvariant(sealedText[letter]) + sealedText.Substring(letter + 1)), "output codec", "base16"), Is.EqualTo(""), "one letter in upper case");
            string asUuid = Body(Encrypt("hi there", "output codec", "uuid"));
            Assert.That(Decrypt(Seal(asUuid), "output codec", "uuid"), Is.EqualTo("hi there"));
            Assert.That(asUuid, Is.EqualTo(asUuid.ToLowerInvariant()), "what the writer writes");
            Assert.That(Decrypt(Seal(asUuid.ToUpperInvariant()), "output codec", "uuid"), Is.EqualTo(""), "uuid in upper case");
            Assert.That(Decrypt(Seal(sealedText + "0"), "output codec", "base16"), Is.EqualTo(""), "a trailing digit the decoder would drop");
            Assert.That(Decrypt(Seal(sealedText + "00"), "output codec", "base16"), Is.EqualTo(""));
            Assert.That(Decrypt(Seal(sealedText + "\n"), "output codec", "base16"), Is.EqualTo(""));
            Assert.That(Decrypt(Seal(sealedText.Substring(0, 10) + "-" + sealedText.Substring(10)), "output codec", "uuid"), Is.EqualTo(""), "dashes");

            string b64 = Body(Encrypt("hi there", "output codec", "base64"));
            Assert.That(Decrypt(Seal(b64), "output codec", "base64"), Is.EqualTo("hi there"));
            Assert.That(Decrypt(Seal(b64.Substring(0, 8) + "\r\n" + b64.Substring(8)), "output codec", "base64"), Is.EqualTo(""), "line breaks");
            Assert.That(Decrypt(Seal(b64 + " "), "output codec", "base64"), Is.EqualTo(""));

            string b4k = Body(Encrypt("hi there", "output codec", "base4096"));
            Assert.That(Decrypt(Seal(b4k), "output codec", "base4096"), Is.EqualTo("hi there"));
            Assert.That(Decrypt(Seal(b4k + "x"), "output codec", "base4096"), Is.EqualTo(""));
            Assert.That(Decrypt(Seal(b4k + b4k.Substring(0, 3)), "output codec", "base4096"), Is.EqualTo(""));
            Assert.That(Decrypt(Seal(b4k.Substring(0, b4k.Length - 1)), "output codec", "base4096"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void TheWrongKeyAndTheWrongContextAreRefused()
        {
            string sealedText = Encrypt("secret", "context", "purse");
            Assert.That(Decrypt(sealedText, "context", "purse"), Is.EqualTo("secret"));
            Assert.That(Decrypt(sealedText), Is.EqualTo(""), "no context");
            Assert.That(Decrypt(sealedText, "context", "Purse"), Is.EqualTo(""));
            Assert.That(Decrypt(sealedText, "context", "purse "), Is.EqualTo(""));
            Assert.That(h.Call(sealedText, "aes", 0, "key", Key16 + Key16, "context", "purse"), Is.EqualTo(""), "another key of the same length");
            byte[] flipped = Convert.FromHexString(Key32); flipped[31] ^= 1;
            Assert.That(h.Call(sealedText, "aes", 0, "key", Convert.ToHexString(flipped), "context", "purse"), Is.EqualTo(""), "one bit of the key");
            Assert.That(h.Call(sealedText, "aes", 0, "key", Key16, "context", "purse"), Is.EqualTo(""), "a shorter key");
            Assert.That(Decrypt(Encrypt("secret"), "context", ""), Is.EqualTo("secret"), "an empty context is no context");
            AssertSilent();
        }

        [Test]
        public void TheWrongOutputCodecAndCharactersOutsideTheCodecAreRefused()
        {
            string b64 = Encrypt("hi there", "output codec", "base64");
            Assert.That(Decrypt(b64, "output codec", "base16"), Is.EqualTo(""));
            Assert.That(Decrypt(b64, "output codec", "base4096"), Is.EqualTo(""));
            Assert.That(Decrypt(b64), Is.EqualTo(""), "base4096 by default");
            string b4k = Encrypt("hi there");
            Assert.That(Decrypt(b4k, "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt(b4k, "output codec", "base16"), Is.EqualTo(""));
            Assert.That(Decrypt("!!!!:HAL2", "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt("zz:HAL2", "output codec", "base16"), Is.EqualTo(""));
            Assert.That(Decrypt("\uD800\uD800:HAL2", "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt("\uD800:HAL2", "output codec", "base4096"), Is.EqualTo(""));
            Assert.That(Decrypt(Seal(new string('☃', 100)), "output codec", "base4096"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void AnEmptyBodyAndTextThatIsNotACiphertextAreRefused()
        {
            Assert.That(Decrypt(":HAL2"), Is.EqualTo(""));
            Assert.That(Decrypt(":HAL2", "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt("hello"), Is.EqualTo(""));
            Assert.That(Decrypt("hello world, not a ciphertext", "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt(":HAL2:HAL2"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void ADifferentSuffixOrNoneIsRefusedWithoutAVector()
        {
            string body = Body(Encrypt("hi there", "output codec", "base64"));
            foreach (string suffix in new[] { ":HAL3", ":hal2", ":Hal2", ":HAL1", ":HAL22", ":HAL02", ":HAL", "HAL2", ";HAL2", ":HAL2 ", ":HAL2\n", " :HAL2", ":HAL2:", "", ":HAL0", ":HAL9999999999" })
                Assert.That(Decrypt(body + suffix, "output codec", "base64"), Is.EqualTo(""), "'" + suffix + "'");
            // the marker at the front, where an earlier draft of this format had it, is not a marker
            Assert.That(Decrypt("HAL2:" + body, "output codec", "base64"), Is.EqualTo(""));
            Assert.That(Decrypt("HAL2:" + body + ":HAL2", "output codec", "base64"), Is.EqualTo(""), "the whole of it is not a body");
            AssertSilent();
        }

        [Test]
        public void AMarkInTheMiddleIsPartOfTheBodyAndTheBodyMustBeValid()
        {
            string text = Encrypt("hi there", "output codec", "base64");
            Assert.That(Decrypt(text, "output codec", "base64"), Is.EqualTo("hi there"));
            Assert.That(Decrypt(text.Substring(0, 6) + ":HAL2" + text.Substring(6), "output codec", "base64"), Is.EqualTo(""));
            AssertSilent();
        }

        [Test]
        public void ACombiningMarkAtTheStartOfTheBodyDoesNotHideTheMarker()
        {
            // The base4096 alphabet has combining marks, which attach to the character before them: right behind a marker at the
            // front, a culture-sensitive comparison could stop seeing it. At the back, nothing follows the marker.
            byte[] plain = Encoding.UTF8.GetBytes("a mark first");
            byte[] key = Convert.FromHexString(Key32);
            string body = null;
            for (int first = 0; first < 4096 && body == null; first++)
            {
                byte[] candidate = new byte[24];
                candidate[0] = (byte)(first >> 4);
                candidate[1] = (byte)((first & 0xF) << 4);
                byte[] sealedBytes = IwAesV2.Encrypt(plain, key, Array.Empty<byte>(), candidate);
                string text = h.Encode(sealedBytes, "base4096");
                var category = char.GetUnicodeCategory(text[0]);
                bool isMark = category == System.Globalization.UnicodeCategory.NonSpacingMark || category == System.Globalization.UnicodeCategory.SpacingCombiningMark || category == System.Globalization.UnicodeCategory.EnclosingMark;
                // a mark that really does disturb a culture-sensitive test for a marker in front of it
                if (isMark && !("HAL2:" + text).StartsWith("HAL2:", StringComparison.CurrentCulture))
                    body = text;
            }
            Assert.That(body, Is.Not.Null, "some base4096 character is a combining mark that a culture-sensitive StartsWith(\"HAL2:\") would not see behind the colon");
            Assert.That(Decrypt(Seal(body), "output codec", "base4096"), Is.EqualTo("a mark first"));
            foreach (string culture in new[] { "en-US", "tr-TR", "ja-JP", "de-DE" })
            {
                var before = System.Globalization.CultureInfo.CurrentCulture;
                try
                {
                    System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
                    Assert.That(Decrypt(Seal(body), "output codec", "base4096"), Is.EqualTo("a mark first"), culture);
                }
                finally
                {
                    System.Globalization.CultureInfo.CurrentCulture = before;
                }
            }
            AssertSilent();
        }

        // ---- culture ---------------------------------------------------------------------------------------------------

        [Test]
        public void ACulturalSettingOfTheRegionDoesNotChangeWhatNamesMean()
        {
            // OpenSim/Framework/Culture.cs sets the thread culture from configuration. In Turkish the upper case of i is not
            // I once lower-cased with the current culture ("UUID" becomes "uuid" with a dotless i, which names no codec).
            var before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
                Assert.That("I".ToLower(), Is.EqualTo("\u0131"), "the culture is Turkish");

                string key = h.Encode(Convert.FromHexString(Key32), "uuid");
                string sealedText = h.Call("balance=100", "aes", 1, "KEY", key, "KEY CODEC", "UUID", "OUTPUT CODEC", "UUID", "CONTEXT", "purse");
                Assert.That(sealedText, Does.EndWith(":HAL2").Using(StringComparison.Ordinal));
                Assert.That(h.Call(sealedText, "aes", 0, "KEY", key, "KEY CODEC", "UUID", "OUTPUT CODEC", "UUID", "CONTEXT", "purse"), Is.EqualTo("balance=100"));

                // the same text in the codecs, the input codec and the old format's mode, all by upper-case names
                string input = h.Encode(Encoding.UTF8.GetBytes("bytes"), "uuid");
                string fromInput = h.Call(input, "aes", 1, "key", Key32, "INPUT CODEC", "UUID");
                Assert.That(h.Call(fromInput, "aes", 0, "key", Key32), Is.EqualTo("bytes"));
                string old = h.Call("old text", "aes", 1, "key", Key32, "vector", Vector, "MODE", "CBC", "OUTPUT CODEC", "BASE64");
                Assert.That(h.Call(old, "aes", 0, "key", Key32, "vector", Vector, "OUTPUT CODEC", "BASE64"), Is.EqualTo("old text"));
                Assert.That(h.Call("password", "aes-key", 1, "salt", "saltsalt", "OUTPUT CODEC", "UUID"), Is.EqualTo("465a78ac43f54af013fbb9a7f6bd150a402367233e65d4df971ffbf93a4bd125"), "a key is 32 bytes: 64 hexadecimal characters, no dashes");
                Assert.That(h.DebugMessages.Select(m => m.Text), Has.All.Contain("old-format"), "the only thing said is the notice that the old format was read");
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        [Test]
        public void Base4096PaddingIsReadAsTheCharacterEqualsSignAndNothingCultureDependent()
        {
            // The decoder looks for "=" or "==" at the end of the text. With the current culture's comparison an ignorable
            // character after the padding (a soft hyphen) hides it and the padding is still taken as padding; compared as the
            // characters they are, the padding is in the middle and the soft hyphen is part of the text. (Texts like these are
            // not ciphertext: a version 2 body is compared with what the writer writes, and fails there either way.)
            string x = h.Call("0102", "base4096", 1, "input codec", "base16");
            Assert.That(x, Does.EndWith("==").Using(StringComparison.Ordinal));
            Assert.That(h.Call(x, "base16", 1, "input codec", "base4096"), Is.EqualTo("0102"));
            Assert.That(h.Call(x + "­", "base16", 1, "input codec", "base4096"), Is.EqualTo("010200"));
        }

        // ---- mistakes in the call: an error on the debug channel, "", and the script goes on --------------------------------

        public static IEnumerable<TestCaseData> CallMistakes()
        {
            // name, parameters
            yield return new TestCaseData("no key", new[] { "output codec", "base64" });
            yield return new TestCaseData("blank key", new[] { "key", "" });
            yield return new TestCaseData("key of 15 bytes", new[] { "key", "000102030405060708090a0b0c0d0e" });
            yield return new TestCaseData("key of 33 bytes", new[] { "key", Key32 + "00" });
            yield return new TestCaseData("key of 8 bytes", new[] { "key", "0001020304050607" });
            yield return new TestCaseData("key that is not hex", new[] { "key", "zz" + Key32.Substring(2) });
            yield return new TestCaseData("key not in its codec", new[] { "key", Key32, "key codec", "base64" });
            yield return new TestCaseData("key in the wrong codec (base4096)", new[] { "key", Key32, "key codec", "base4096" });
            yield return new TestCaseData("unknown key codec", new[] { "key", Key32, "key codec", "rot13" });
            yield return new TestCaseData("unknown output codec", new[] { "key", Key32, "output codec", "rot13" });
            yield return new TestCaseData("blank output codec", new[] { "key", Key32, "output codec", "" });
            yield return new TestCaseData("unknown input codec", new[] { "key", Key32, "input codec", "rot13" });
            yield return new TestCaseData("vector too short", new[] { "key", Key32, "vector", "a0a1" });
            yield return new TestCaseData("vector too long", new[] { "key", Key32, "vector", Vector + "00" });
            yield return new TestCaseData("vector not hex", new[] { "key", Key32, "vector", "zz" + Vector.Substring(2) });
        }

        [TestCaseSource(nameof(CallMistakes))]
        public void AMistakeInTheCallReportsAndReturnsEmptyOnEncrypt(string name, string[] parameters)
        {
            AssertOneError(h.Call("some text", "aes", 1, parameters));
        }

        [TestCaseSource(nameof(CallMistakes))]
        public void AMistakeInTheCallReportsAndReturnsEmptyOnDecrypt(string name, string[] parameters)
        {
            AssertOneError(h.Call(Encrypt("some text") /* made with a good key */, "aes", 0, parameters));
        }

        [Test]
        public void KeysAreCheckedBeforeTheDataIsLookedAt()
        {
            // junk to decrypt with a bad key is still a bad key
            AssertOneError(h.Call("junk", "aes", 0, "key", "00"));
        }

        [Test]
        public void AesKeyMistakesReportAndDoNotStopTheScript()
        {
            AssertOneError(h.Call("password", "aes-key", 1));
            h.ClearMessages();
            AssertOneError(h.Call("password", "aes-key", 1, "rounds", "8"));
            h.ClearMessages();
            foreach (string rounds in new[] { "abc", "", "1.5", "99999999999", "0x10" })
            {
                AssertOneError(h.Call("password", "aes-key", 1, "salt", "saltsalt", "rounds", rounds));
                h.ClearMessages();
            }
            foreach (string rounds in new[] { "0", "-1", "1025" })
            {
                AssertOneError(h.Call("password", "aes-key", 1, "salt", "saltsalt", "rounds", rounds));
                h.ClearMessages();
            }
            AssertOneError(h.Call("", "aes-key", 1, "salt", "saltsalt"));
            h.ClearMessages();
            AssertOneError(h.Call("password", "aes-key", 1, "salt", ""));
            h.ClearMessages();
            AssertOneError(h.Call("password", "aes-key", 1, "salt", "saltsalt", "output codec", "rot13"));
            h.ClearMessages();
            // the answer is unchanged for good calls
            Assert.That(h.Call("password", "aes-key", 1, "salt", "saltsalt"), Is.EqualTo("465a78ac43f54af013fbb9a7f6bd150a402367233e65d4df971ffbf93a4bd125"));
            AssertSilent();
        }

        [Test]
        public void AnInputCodecMeansNothingToAesKeyAndNeverStopsTheScript()
        {
            // "input codec" is read by the codecs that take str as encoded text; aes-key takes a password, so the parameter is
            // ignored, as it always was for a password that happened to be valid in the codec. A password that is not must not
            // throw the codec's decoder into the script (ADR scripting/0002, point 5).
            foreach (string inputCodec in new[] { "base16", "uuid", "base64", "base64-safe", "base4096", "BASE16" })
                foreach (string password in new[] { "not hex!", "x", "%", "====", "café ☃" })
                {
                    string result = null;
                    Assert.DoesNotThrow(() => result = h.Call(password, "aes-key", 1, "salt", "s", "input codec", inputCodec), inputCodec + " " + password);
                    Assert.That(result, Is.EqualTo(h.Call(password, "aes-key", 1, "salt", "s")), inputCodec + " " + password);
                    Assert.That(result, Has.Length.EqualTo(64));
                }
            AssertSilent();
            // a password that is not text is still a mistake in the call, with an input codec too
            AssertOneError(h.Call("pass\uD800word", "aes-key", 1, "salt", "s", "input codec", "base16"));
            h.ClearMessages();
            // and a codec that does not exist is a mistake
            AssertOneError(h.Call("password", "aes-key", 1, "salt", "s", "input codec", "rot13"));
        }

        [Test]
        public void ALoneSurrogateInAPasswordIsAMistakeNotAStoppedScript()
        {
            AssertOneError(h.Call("pass\uD800word", "aes-key", 1, "salt", "saltsalt"));
        }

        [Test]
        public void ADataFailureNeverStopsTheScriptWhatTheCodec()
        {
            // inputs that make the codecs' own decoders throw
            foreach (string codec in new[] { "base16", "uuid", "base64", "base64-safe", "base4096" })
                foreach (string junk in new[] { "x", "zz", "%", "\uD800", "====", "\u0000", new string('☃', 7), new string('~', 9) + ":HAL2" })
                {
                    Assert.DoesNotThrow(() => h.Call(Seal(junk), "aes", 0, "key", Key32, "output codec", codec), codec + junk);
                    Assert.DoesNotThrow(() => h.Call(junk, "aes", 0, "key", Key32, "output codec", codec, "vector", Vector), codec + junk);
                    Assert.DoesNotThrow(() => h.Call(junk, "aes", 1, "key", Key32, "input codec", codec), codec + junk);
                }
            AssertSilent();
        }
    }
}
