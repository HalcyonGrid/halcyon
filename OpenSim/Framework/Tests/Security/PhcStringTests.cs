using System;
using Halcyon.Security;
using NUnit.Framework;

namespace OpenSim.Framework.Tests.Security
{
    [TestFixture]
    public class PhcStringTests
    {
        private static readonly byte[] Salt = new byte[16] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
        private static readonly byte[] Hash = new byte[32] { 255, 254, 253, 252, 251, 250, 249, 248, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23 };

        private static string Valid(string parameters = "m=19456,t=2,p=1")
        {
            return new PhcString(19456, 2, 1, Salt, Hash).ToString().Replace("m=19456,t=2,p=1", parameters);
        }

        [Test]
        public void EncodesAsTheSpecificationSays()
        {
            string text = new PhcString(19456, 2, 1, Salt, Hash).ToString();

            Assert.That(text, Does.StartWith("$argon2id$v=19$m=19456,t=2,p=1$"));
            Assert.That(text.Substring(text.IndexOf("p=1$") + 4), Does.Not.Contain("="), "no padding after the parameters");
        }

        [Test]
        public void Base64HasNoPadding()
        {
            string text = new PhcString(19456, 2, 1, Salt, Hash).ToString();
            string[] fields = text.Split('$');

            Assert.That(fields[4], Does.Not.Contain("="));
            Assert.That(fields[5], Does.Not.Contain("="));
            Assert.That(fields[4], Is.EqualTo("AQIDBAUGBwgJCgsMDQ4PEA"));
        }

        [Test]
        public void RoundTrips()
        {
            Assert.That(PhcString.TryParse(new PhcString(19456, 2, 1, Salt, Hash).ToString(), out PhcString parsed), Is.True);
            Assert.That(parsed.MemoryKib, Is.EqualTo(19456));
            Assert.That(parsed.Iterations, Is.EqualTo(2));
            Assert.That(parsed.Parallelism, Is.EqualTo(1));
            Assert.That(parsed.Salt, Is.EqualTo(Salt));
            Assert.That(parsed.Hash, Is.EqualTo(Hash));
        }

        [Test]
        public void ReadsTheReferenceImplementationsOutput()
        {
            // From the argon2 reference implementation's README, one of the cross-checks of the PHC format.
            Assert.That(PhcString.TryParse("$argon2id$v=19$m=65536,t=2,p=1$c29tZXNhbHQ$CTFhFdXPJO1aFaMaO6Mm5c8y7cJHAph8ArZWb2GRPPc", out PhcString parsed), Is.True);
            Assert.That(parsed.MemoryKib, Is.EqualTo(65536));
            Assert.That(parsed.Salt, Is.EqualTo(System.Text.Encoding.ASCII.GetBytes("somesalt")));
            Assert.That(parsed.Hash.Length, Is.EqualTo(32));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a hash")]
        [TestCase("$argon2i$v=19$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]  // argon2i, not id
        [TestCase("$argon2d$v=19$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]
        [TestCase("$argon2id$v=16$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]  // an old version
        [TestCase("$argon2id$v=20$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]  // an unknown one
        [TestCase("$argon2id$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]      // no version
        [TestCase("argon2id$v=19$m=19456,t=2,p=1$AQIDBAUGBwgJCgsMDQ4PEA$//79/Pv6+fgAAQIDBAUGBwgJCgsMDQ4PEBESExQVFhc")]   // no leading $
        public void ReadsOnlyArgon2idVersion19InTheExpectedShape(string text)
        {
            Assert.That(PhcString.TryParse(text, out PhcString parsed), Is.False);
            Assert.That(parsed, Is.Null);
        }

        [TestCase("m=19456,t=2")]                    // a parameter missing
        [TestCase("t=2,m=19456,p=1")]                // out of order
        [TestCase("m=19456,t=2,p=1,x=1")]            // an extra one
        [TestCase("m=19456,t=2,q=1")]                // an unknown one
        [TestCase("m=019456,t=2,p=1")]               // leading zero
        [TestCase("m=+19456,t=2,p=1")]               // a sign
        [TestCase("m=-19456,t=2,p=1")]
        [TestCase("m=19456,t=0,p=1")]                // no passes
        [TestCase("m=19456,t=2,p=0")]                // no lanes
        [TestCase("m=7,t=2,p=1")]                    // under 8 * p KiB
        [TestCase("m=15,t=2,p=2")]
        [TestCase("m=1048577,t=2,p=1")]              // over 1 GiB
        [TestCase("m=2147483648,t=2,p=1")]           // overflows an int
        [TestCase("m=99999999999,t=2,p=1")]
        [TestCase("m=19456,t=65,p=1")]               // absurd passes
        [TestCase("m=19456,t=2,p=17")]               // absurd lanes
        [TestCase("m=,t=2,p=1")]
        [TestCase("m=1e4,t=2,p=1")]
        [TestCase("m=19456 ,t=2,p=1")]
        public void RefusesParametersThatAreMalformedOrAbsurd(string parameters)
        {
            Assert.That(PhcString.TryParse(Valid(parameters), out _), Is.False, parameters);
        }

        [Test]
        public void AcceptsTheLargestSafeMemory()
        {
            Assert.That(PhcString.TryParse(Valid("m=1048576,t=2,p=1"), out _), Is.True);
        }

        [Test]
        public void RefusesAMalformedSaltOrHash()
        {
            string valid = Valid();
            string[] f = valid.Split('$');

            string With(int index, string value)
            {
                string[] copy = (string[])f.Clone();
                copy[index] = value;
                return string.Join("$", copy);
            }

            Assert.That(PhcString.TryParse(valid, out _), Is.True);
            Assert.That(PhcString.TryParse(With(4, ""), out _), Is.False, "empty salt");
            Assert.That(PhcString.TryParse(With(5, ""), out _), Is.False, "empty hash");
            Assert.That(PhcString.TryParse(With(4, "AQID"), out _), Is.False, "3-byte salt");
            Assert.That(PhcString.TryParse(With(5, "AQIDBAUGBwgJCgsMDQ4P"), out _), Is.False, "15-byte hash");
            Assert.That(PhcString.TryParse(With(4, f[4] + "="), out _), Is.False, "padding");
            Assert.That(PhcString.TryParse(With(4, f[4].Substring(0, 5) + "!" + f[4].Substring(6)), out _), Is.False, "not base64");
            Assert.That(PhcString.TryParse(With(5, f[5].Substring(0, f[5].Length - 1)), out _), Is.False, "truncated hash");
            Assert.That(PhcString.TryParse(With(5, f[5] + "!"), out _), Is.False, "hash with a stray character");
            Assert.That(PhcString.TryParse(With(5, f[5] + "AA"), out _), Is.False, "hash with a length no base64 has");
            Assert.That(PhcString.TryParse(With(4, new string('A', 200)), out _), Is.False, "oversized salt");
            Assert.That(PhcString.TryParse(valid + "$extra", out _), Is.False, "trailing field");
            Assert.That(PhcString.TryParse(valid + " ", out _), Is.False, "trailing space");
        }

        [Test]
        public void RefusesANonCanonicalBase64Tail()
        {
            // 16 bytes encode to 22 characters whose last one carries only 2 data bits; 'B' sets a spare bit that 'A' does not.
            string canonical = Valid();
            string[] f = canonical.Split('$');
            Assert.That(f[4], Does.EndWith("EA"));
            f[4] = f[4].Substring(0, f[4].Length - 1) + "B";

            Assert.That(PhcString.TryParse(string.Join("$", f), out _), Is.False);
        }

        [Test]
        public void ARidiculouslyLongStringIsRefusedWithoutWork()
        {
            Assert.That(PhcString.TryParse("$argon2id$v=19$m=19456,t=2,p=1$" + new string('A', 100000), out _), Is.False);
        }
    }
}
