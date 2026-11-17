using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Security
{
    [TestFixture]
    public class Argon2idHasherTests
    {
        private const string Secret = "5f4dcc3b5aa765d61d8327deb882cf99";

        /// <summary>Cheap parameters for the tests that do not care about the cost.</summary>
        private static Argon2idHasher Cheap(int maxConcurrent = 4)
        {
            return new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = maxConcurrent });
        }

        private static byte[] Fill(int length, byte value)
        {
            byte[] bytes = new byte[length];
            Array.Fill(bytes, value);
            return bytes;
        }

        [Test]
        public void Rfc9106Section53TestVector()
        {
            // The RFC's Argon2id vector, with its optional secret and associated data. It reproduced in the spike
            // (ADR 0021), so a failure here means the wrapper is wrong, not the library.
            byte[] tag = Cheap().Compute(
                password: Fill(32, 0x01), salt: Fill(16, 0x02), secret: Fill(8, 0x03), additional: Fill(12, 0x04),
                memoryKib: 32, iterations: 3, parallelism: 4, length: 32);

            Assert.That(Convert.ToHexString(tag).ToLowerInvariant(),
                Is.EqualTo("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659"));
        }

        [Test]
        public void HashesAndVerifies()
        {
            Argon2idHasher hasher = Cheap();
            string phc = hasher.Hash(Secret);

            Assert.That(hasher.Verify(Secret, phc), Is.True);
        }

        [Test]
        public void ADifferentSecretFails()
        {
            Argon2idHasher hasher = Cheap();
            string phc = hasher.Hash(Secret);

            Assert.That(hasher.Verify("5f4dcc3b5aa765d61d8327deb882cf98", phc), Is.False);
            Assert.That(hasher.Verify(Secret.ToUpperInvariant(), phc), Is.False, "the secret is compared as given: LoginSecret lower-cases it first");
            Assert.That(hasher.Verify("", phc), Is.False);
            Assert.That(hasher.Verify(null, phc), Is.False);
        }

        [Test]
        public void ATamperedStringFails()
        {
            Argon2idHasher hasher = Cheap();
            string phc = hasher.Hash(Secret);
            string[] f = phc.Split('$');

            // Flip a bit of the hash, of the salt, and each parameter.
            string FlipFirst(string b64)
            {
                char c = b64[0];
                return (c == 'A' ? 'B' : 'A') + b64.Substring(1);
            }

            string[] hashFlipped = (string[])f.Clone();
            hashFlipped[5] = FlipFirst(f[5]);
            string[] saltFlipped = (string[])f.Clone();
            saltFlipped[4] = FlipFirst(f[4]);
            string[] iterations = (string[])f.Clone();
            iterations[3] = "m=256,t=2,p=1";
            string[] memory = (string[])f.Clone();
            memory[3] = "m=512,t=1,p=1";

            Assert.That(hasher.Verify(Secret, string.Join("$", hashFlipped)), Is.False);
            Assert.That(hasher.Verify(Secret, string.Join("$", saltFlipped)), Is.False);
            Assert.That(hasher.Verify(Secret, string.Join("$", iterations)), Is.False);
            Assert.That(hasher.Verify(Secret, string.Join("$", memory)), Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a phc string")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf99")]
        [TestCase("5f4dcc3b5aa765d61d8327deb882cf99")]
        public void AMalformedStoredStringIsAFailedLoginNotAnException(string phc)
        {
            Assert.That(Cheap().Verify(Secret, phc), Is.False);
        }

        [Test]
        public void TheStoredStringIsNotAcceptedAsTheSecret()
        {
            Argon2idHasher hasher = Cheap();
            string phc = hasher.Hash(Secret);

            Assert.That(hasher.Verify(phc, phc), Is.False);
        }

        [Test]
        public void TwoHashesOfTheSameSecretDifferByTheirSalt()
        {
            Argon2idHasher hasher = Cheap();

            string a = hasher.Hash(Secret);
            string b = hasher.Hash(Secret);

            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(a.Split('$')[4], Has.Length.EqualTo(22), "16 bytes of salt in base64 without padding");
            Assert.That(hasher.Verify(Secret, a), Is.True);
            Assert.That(hasher.Verify(Secret, b), Is.True);
        }

        [Test]
        public void TheConfiguredParametersAreWritten()
        {
            Argon2idHasher hasher = new Argon2idHasher(new Argon2Settings { MemoryKib = 1024, Iterations = 3, Parallelism = 2 });

            string phc = hasher.Hash(Secret);

            Assert.That(phc, Does.StartWith("$argon2id$v=19$m=1024,t=3,p=2$"));
            Assert.That(PhcString.TryParse(phc, out PhcString parsed), Is.True);
            Assert.That(parsed.Hash.Length, Is.EqualTo(32));
            Assert.That(hasher.Verify(Secret, phc), Is.True);
        }

        [Test]
        public void TheDefaultsAreTheOwaspMinimum()
        {
            Argon2idHasher hasher = new Argon2idHasher();

            Assert.That(hasher.Hash(Secret), Does.StartWith("$argon2id$v=19$m=19456,t=2,p=1$"));
        }

        [Test]
        public void VerifyUsesTheParametersInTheStringNotTheConfiguredOnes()
        {
            string old = new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1 }).Hash(Secret);
            Argon2idHasher stronger = new Argon2idHasher(new Argon2Settings { MemoryKib = 1024, Iterations = 2 });

            Assert.That(stronger.Verify(Secret, old), Is.True);
        }

        [Test]
        public void NeedsRehashWhenAnyParameterIsBelowTheConfiguredOne()
        {
            Argon2idHasher low = new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1 });
            string phc = low.Hash(Secret);

            Assert.That(low.NeedsRehash(phc), Is.False);
            Assert.That(new Argon2idHasher(new Argon2Settings { MemoryKib = 512, Iterations = 1, Parallelism = 1 }).NeedsRehash(phc), Is.True, "memory");
            Assert.That(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 2, Parallelism = 1 }).NeedsRehash(phc), Is.True, "iterations");
            Assert.That(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 2 }).NeedsRehash(phc), Is.True, "parallelism");
        }

        [Test]
        public void NeedsNoRehashWhenTheStoredCostIsHigher()
        {
            string strong = new Argon2idHasher(new Argon2Settings { MemoryKib = 1024, Iterations = 3, Parallelism = 2 }).Hash(Secret);

            Assert.That(Cheap().NeedsRehash(strong), Is.False, "an operator who lowers the cost does not trigger a rewrite of every hash");
        }

        [Test]
        public void ANeverReadableStringNeedsRehash()
        {
            Assert.That(Cheap().NeedsRehash("garbage"), Is.True);
            Assert.That(Cheap().NeedsRehash(null), Is.True);
        }

        [Test]
        public void TheSemaphoreBoundsConcurrency()
        {
            Argon2idHasher hasher = new Argon2idHasher(new Argon2Settings { MemoryKib = 4096, Iterations = 1, Parallelism = 1, MaxConcurrent = 2 });

            Task[] tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => hasher.Hash(Secret))).ToArray();
            Task.WaitAll(tasks);

            Assert.That(hasher.Computations, Is.EqualTo(8));
            Assert.That(hasher.PeakConcurrency, Is.LessThanOrEqualTo(2));
            Assert.That(hasher.PeakConcurrency, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void TheLimitOfOneRunsThemOneAtATime()
        {
            Argon2idHasher hasher = new Argon2idHasher(new Argon2Settings { MemoryKib = 4096, Iterations = 1, Parallelism = 1, MaxConcurrent = 1 });
            string phc = hasher.Hash(Secret);

            Parallel.For(0, 6, new ParallelOptions { MaxDegreeOfParallelism = 6 }, _ => Assert.That(hasher.Verify(Secret, phc), Is.True));

            Assert.That(hasher.PeakConcurrency, Is.EqualTo(1));
        }

        [Test]
        public async Task TheAsyncMethodsShareTheSameLimit()
        {
            Argon2idHasher hasher = new Argon2idHasher(new Argon2Settings { MemoryKib = 4096, Iterations = 1, Parallelism = 1, MaxConcurrent = 2 });
            string phc = await hasher.HashAsync(Secret);

            bool[] results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => hasher.VerifyAsync(Secret, phc)));

            Assert.That(results, Is.All.True);
            Assert.That(hasher.PeakConcurrency, Is.LessThanOrEqualTo(2));
            Assert.That(await hasher.VerifyAsync("5f4dcc3b5aa765d61d8327deb882cf98", phc), Is.False);
        }

        [Test]
        public void TheDummyVerificationDoesTheWorkOfARealOne()
        {
            Argon2idHasher hasher = Cheap();

            hasher.RunDummyVerification();
            long afterFirst = hasher.Computations;
            hasher.RunDummyVerification();
            long afterSecond = hasher.Computations;

            Assert.That(afterFirst, Is.EqualTo(2), "the first run makes its dummy hash, then verifies against it");
            Assert.That(afterSecond - afterFirst, Is.EqualTo(1), "after that one Argon2id computation each, as a login for a real name costs");
        }

        [Test]
        public void SettingsAreValidated()
        {
            Assert.Throws<ArgumentException>(() => new Argon2idHasher(new Argon2Settings { MemoryKib = 4 }));
            Assert.Throws<ArgumentException>(() => new Argon2idHasher(new Argon2Settings { MemoryKib = PhcString.MaxMemoryKib + 1 }));
            Assert.Throws<ArgumentException>(() => new Argon2idHasher(new Argon2Settings { Iterations = 0 }));
            Assert.Throws<ArgumentException>(() => new Argon2idHasher(new Argon2Settings { Parallelism = 0 }));
            Assert.Throws<ArgumentException>(() => new Argon2idHasher(new Argon2Settings { MaxConcurrent = 0 }));
        }

        [Test]
        public void NoExceptionMessageCarriesTheSecretOrTheHash()
        {
            Argon2idHasher hasher = Cheap();
            string phc = hasher.Hash(Secret);

            // The only place that throws is the settings check; it names settings and nothing else.
            ArgumentException e = Assert.Throws<ArgumentException>(() => new Argon2Settings { MemoryKib = 4 }.Validate());
            Assert.That(e.Message, Does.Not.Contain(Secret));
            Assert.That(e.Message, Does.Not.Contain(phc));
        }
    }
}
