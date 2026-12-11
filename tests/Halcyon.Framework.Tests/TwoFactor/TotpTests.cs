using System;
using System.Linq;
using System.Text;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// The code function of two-factor login (ADR 0051 decision 12.2, brief 123 item C5 stage 1): RFC 4226's truncation and RFC 6238's time-based codes with HMAC-SHA-1, written in-house (no package), checked against the
    /// documents' own test values. The RFC 6238 appendix prints eight digits; the six a viewer's authenticator shows are the last six of them.
    /// </summary>
    [TestFixture]
    public sealed class TotpTests
    {
        // RFC 4226 appendix D and RFC 6238 appendix B both use this 20-byte key.
        private static readonly byte[] RfcKey = Encoding.ASCII.GetBytes("12345678901234567890");

        // RFC 6238 appendix B, SHA-1 column: the time, and the eight digits the RFC prints.
        [TestCase(59L, "94287082")]
        [TestCase(1111111109L, "07081804")]
        [TestCase(1111111111L, "14050471")]
        [TestCase(1234567890L, "89005924")]
        [TestCase(2000000000L, "69279037")]
        [TestCase(20000000000L, "65353130")]
        public void Rfc6238SHA1ValuesAreProducedAtEightDigitsAndTheLastSixAtSix(long time, string eight)
        {
            Assert.That(Totp.Code(RfcKey, time, digits: 8), Is.EqualTo(eight));
            Assert.That(Totp.Code(RfcKey, time), Is.EqualTo(eight.Substring(2)));
        }

        // RFC 4226 appendix D: the six-digit HOTP of counters 0 to 9.
        [TestCase(0L, "755224")]
        [TestCase(1L, "287082")]
        [TestCase(2L, "359152")]
        [TestCase(3L, "969429")]
        [TestCase(4L, "338314")]
        [TestCase(5L, "254676")]
        [TestCase(6L, "287922")]
        [TestCase(7L, "162583")]
        [TestCase(8L, "399871")]
        [TestCase(9L, "520489")]
        public void Rfc4226AppendixDHotpValuesAreProduced(long counter, string expected)
        {
            Assert.That(Totp.Hotp(RfcKey, counter), Is.EqualTo(expected));
        }

        [Test]
        public void TheTruncationOfRfc4226ReadsTheOffsetFromTheLastNibbleAndDropsTheTopBit()
        {
            // The example of RFC 4226 section 5.4: the offset is 0xa and the four bytes 50ef7f19 give 1357872921.
            byte[] section54 = Convert.FromHexString("1f8698690e02ca16618550ef7f19da8e945b555a");
            Assert.That(Totp.Truncate(section54), Is.EqualTo(1357872921));

            // Appendix D's counter 0: the HMAC cc93cf18508d94934c64b65d8ba7667fb7cde4b0 (offset 0, top bit of cc dropped) is 4c93cf18 = 1284755224.
            byte[] counter0 = Convert.FromHexString("cc93cf18508d94934c64b65d8ba7667fb7cde4b0");
            Assert.That(Totp.Truncate(counter0), Is.EqualTo(1284755224));
        }

        [Test]
        public void TheStepIsTheTimeDividedByThirtySeconds()
        {
            Assert.That(Totp.StepAt(0), Is.EqualTo(0));
            Assert.That(Totp.StepAt(29), Is.EqualTo(0));
            Assert.That(Totp.StepAt(30), Is.EqualTo(1));
            Assert.That(Totp.StepAt(1111111109), Is.EqualTo(37037036));
        }

        [Test]
        public void ACodeIsAlwaysSixDigitsWithItsLeadingZeros()
        {
            // 1111111109 gives 07081804 at eight digits: the six are 081804, a leading zero kept.
            Assert.That(Totp.Code(RfcKey, 1111111109), Is.EqualTo("081804"));
            for (long step = 0; step < 300; step++)
                Assert.That(Totp.Hotp(RfcKey, step), Has.Length.EqualTo(6).And.Matches("^[0-9]{6}$"));
        }

        // The window: the step before, the current one and the next.

        [Test]
        public void TheStepBeforeTheCurrentOneAndTheNextAreAccepted()
        {
            long now = 1111111111;
            long step = Totp.StepAt(now);

            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step - 1), now, 0, out long matched), Is.True);
            Assert.That(matched, Is.EqualTo(step - 1));
            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step), now, 0, out matched), Is.True);
            Assert.That(matched, Is.EqualTo(step));
            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step + 1), now, 0, out matched), Is.True);
            Assert.That(matched, Is.EqualTo(step + 1));
        }

        [Test]
        public void TwoStepsAwayIsNotAccepted()
        {
            long now = 1111111111;
            long step = Totp.StepAt(now);

            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step - 2), now, 0, out _), Is.False);
            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step + 2), now, 0, out _), Is.False);
        }

        [Test]
        public void AStepNotAboveTheLastAcceptedOneIsNotAcceptedWhateverItsCode()
        {
            long now = 1111111111;
            long step = Totp.StepAt(now);

            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step), now, step, out _), Is.False, "the same step again");
            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step - 1), now, step, out _), Is.False, "an earlier one");
            Assert.That(Totp.TryMatch(RfcKey, Totp.Hotp(RfcKey, step + 1), now, step, out long next), Is.True, "a later one");
            Assert.That(next, Is.EqualTo(step + 1));
        }

        [TestCase("")]
        [TestCase("12345")]
        [TestCase("1234567")]
        [TestCase("abcdef")]
        [TestCase("12 456")]
        public void AnInputThatIsNotSixDigitsNeverMatches(string input)
        {
            Assert.That(Totp.TryMatch(RfcKey, input, 1111111111, 0, out _), Is.False);
        }

        [Test]
        public void ANullInputNeverMatchesAndDoesNotThrow()
        {
            Assert.That(Totp.TryMatch(RfcKey, null, 1111111111, 0, out _), Is.False);
        }

        // Base 32 (RFC 4648, no padding): what an authenticator app reads and what a resident types.

        [Test]
        public void Base32IsRfc4648AlphabetWithNoPadding()
        {
            Assert.That(Totp.Base32(Encoding.ASCII.GetBytes("foobar")), Is.EqualTo("MZXW6YTBOI"));
            Assert.That(Totp.Base32(Encoding.ASCII.GetBytes("fooba")), Is.EqualTo("MZXW6YTB"));
            Assert.That(Totp.Base32(Encoding.ASCII.GetBytes("foob")), Is.EqualTo("MZXW6YQ"));
            Assert.That(Totp.Base32(Array.Empty<byte>()), Is.EqualTo(""));
        }

        [Test]
        public void AKeyIs20BytesAndTheTextOfItIs32Characters()
        {
            byte[] key = Totp.NewKey();

            Assert.That(key, Has.Length.EqualTo(20));
            Assert.That(Totp.Base32(key), Has.Length.EqualTo(32).And.Matches("^[A-Z2-7]{32}$"));
        }

        [Test]
        public void KeysAreRandom()
        {
            Assert.That(Enumerable.Range(0, 50).Select(_ => Convert.ToHexString(Totp.NewKey())).Distinct().Count(), Is.EqualTo(50));
        }

        [TestCase("MZXW6YTBOI", "foobar")]
        [TestCase("mzxw6ytboi", "foobar")]
        [TestCase("MZXW 6YTB OI", "foobar")]
        [TestCase("MZXW-6YTB-OI", "foobar")]
        [TestCase("MZXW6YTBOI======", "foobar")]
        public void Base32IsReadInAnyLetterCaseWithSpacesDashesAndPadding(string text, string expected)
        {
            Assert.That(Totp.TryDecodeBase32(text, out byte[] bytes), Is.True);
            Assert.That(Encoding.ASCII.GetString(bytes), Is.EqualTo(expected));
        }

        [TestCase("MZXW6YTB1")]
        [TestCase("MZXW6YTB0")]
        [TestCase("MZXW6YT!")]
        [TestCase(null)]
        public void Base32WithACharacterOutsideItsAlphabetIsNotRead(string text)
        {
            Assert.That(Totp.TryDecodeBase32(text, out _), Is.False);
        }

        [Test]
        public void ARoundTripOfRandomKeysIsExact()
        {
            for (int i = 0; i < 20; i++)
            {
                byte[] key = Totp.NewKey();
                Assert.That(Totp.TryDecodeBase32(Totp.Base32(key), out byte[] back), Is.True);
                Assert.That(back, Is.EqualTo(key));
            }
        }
    }
}
