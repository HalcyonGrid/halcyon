using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using NUnit.Framework;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The cost bounds of <c>llSignRSA</c> and <c>llVerifyRSA</c> (the independent review of brief 105 batch S1-2, finding B1): a private key whose CRT parts, private exponent or public exponent are larger than
    /// an honest key's is refused before any big-integer work (the call is synchronous on the script thread: a 14500-bit part held it for 10 seconds), a key that is honest still signs and verifies in every form
    /// the code reads, and the work an owner (and a region) can ask of the script thread is rate limited.
    /// </summary>
    [TestFixture]
    public class LslRsaBoundsTests : LslGapFixture
    {
        private static readonly SecureRandom Rng = new SecureRandom();
        private static readonly RSA Key1024 = RSA.Create(1024);
        private static readonly RSA Key2048 = RSA.Create(2048);
        private static readonly RSA Key4096 = RSA.Create(4096);

        private long now;

        [SetUp]
        public void Clock()
        {
            now = 1_000_000;
            ScriptRegionLimits.For(World).Clock = () => now;
        }

        /// <summary>
        /// The tests of the allowances charge every call its estimate (<see cref="LSLSystemAPI.RsaCostMs"/>, or the least a call is charged) and not the wall-clock time it took: a call is charged the larger of
        /// the two, so on a loaded machine a call that was descheduled mid-way was charged more than its estimate, the ceiling went into debt and an honest owner was refused (which these tests had to allow
        /// for with an off-by-one). A test that is about the real time a call took (a prime modulus, a refusal's speed) keeps the real meter.
        /// </summary>
        private void NominalCharges()
        {
            ScriptRegionLimits.For(World).Meter = elapsedMs => 0.0;
        }

        private LSLSystemAPI Api()
        {
            return ApiOf(Owner);
        }

        private LSLSystemAPI ApiOf(LibreMetaverse.UUID owner)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            return ApiFor(host);
        }

        private static string Pem(string label, byte[] der)
        {
            return "-----BEGIN " + label + "-----\n" + Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks) + "\n-----END " + label + "-----";
        }

        private static BigInteger OddOfBits(int bits)
        {
            return new BigInteger(bits, Rng).SetBit(bits - 1).SetBit(0);
        }

        private static BigInteger Modulus4096()
        {
            return new BigInteger(1, Key4096.ExportParameters(false).Modulus);
        }

        /// <summary>
        /// Calls the function with a key that must be turned away before any big-integer work (the review measured 0.7 to 10 seconds of it: the call is synchronous on the script thread). What is asserted is the
        /// work and not the time it took, which says as much about the machine: the refusal comes from the key's structure, so the library's key object (the check of the modulus, the exponentiation) is never
        /// made, and the one message is the refusal's.
        /// </summary>
        private void Refused(string pem, string function = "sign")
        {
            LSLSystemAPI api = Api();
            api.llSignRSA(Key1024.ExportRSAPrivateKeyPem(), "warm", "sha256");   // a call that does go as far as the library, so that the count below is shown to count
            int made = api.RsaLibraryKeysMade;
            Assert.That(made, Is.EqualTo(1), "the setup: the warm-up call made the library's key");
            Say.Debug.Clear();
            string result = function == "sign" ? api.llSignRSA(pem, "m", "sha256") : api.llVerifyRSA(pem, "m", Convert.ToBase64String(new byte[512]), "sha256").ToString();
            Assert.That(result, function == "sign" ? Is.Empty : Is.EqualTo("0"));
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "one message");
            Assert.That(api.RsaLibraryKeysMade, Is.EqualTo(made), "the library's key was not made: no big-integer work was done for a key that is refused on its structure");
        }

        // ---- oversized private key parts: the review's probes

        [TestCase(4096)]
        [TestCase(8192)]
        [TestCase(12000)]
        [TestCase(14500)]
        public void APrivateKeyWithOversizedCrtPartsIsRefusedAtOnce(int partBits)
        {
            BigInteger n = Modulus4096();
            string pem = Pem("RSA PRIVATE KEY", new RsaPrivateKeyStructure(n, OddOfBits(4000), OddOfBits(4000), OddOfBits(partBits), OddOfBits(partBits), OddOfBits(partBits), OddOfBits(partBits), OddOfBits(64)).GetDerEncoded());

            Refused(pem);

            Assert.That(Say.Debug[0], Does.Contain("failed to import key"));
        }

        [Test]
        public void TheSameOversizedKeyInPkcs8FormIsRefusedAtOnce()
        {
            BigInteger n = Modulus4096();
            byte[] pkcs1 = new RsaPrivateKeyStructure(n, OddOfBits(4000), OddOfBits(4000), OddOfBits(12000), OddOfBits(12000), OddOfBits(12000), OddOfBits(12000), OddOfBits(64)).GetDerEncoded();
            byte[] pkcs8 = new PrivateKeyInfo(new AlgorithmIdentifier(PkcsObjectIdentifiers.RsaEncryption, Org.BouncyCastle.Asn1.DerNull.Instance), Org.BouncyCastle.Asn1.Asn1Object.FromByteArray(pkcs1)).GetDerEncoded();

            Refused(Pem("PRIVATE KEY", pkcs8));
        }

        [Test]
        public void ACrtPartsThatDoNotMultiplyToTheModulusAreRefused()
        {
            // The honest key's own parts under another key's modulus: every size is right, p * q is not n.
            RSAParameters honest = Key4096.ExportParameters(true);
            BigInteger otherN = new BigInteger(1, RSA.Create(4096).ExportParameters(false).Modulus);
            byte[] der = new RsaPrivateKeyStructure(otherN, new BigInteger(1, honest.Exponent), new BigInteger(1, honest.D), new BigInteger(1, honest.P), new BigInteger(1, honest.Q), new BigInteger(1, honest.DP), new BigInteger(1, honest.DQ), new BigInteger(1, honest.InverseQ)).GetDerEncoded();

            Refused(Pem("RSA PRIVATE KEY", der));
        }

        [Test]
        public void APrivateExponentLargerThanTheModulusIsRefused()
        {
            RSAParameters honest = Key4096.ExportParameters(true);
            byte[] der = new RsaPrivateKeyStructure(new BigInteger(1, honest.Modulus), new BigInteger(1, honest.Exponent), OddOfBits(14000), new BigInteger(1, honest.P), new BigInteger(1, honest.Q), new BigInteger(1, honest.DP), new BigInteger(1, honest.DQ), new BigInteger(1, honest.InverseQ)).GetDerEncoded();

            Refused(Pem("RSA PRIVATE KEY", der));
        }

        [Test]
        public void APrivateKeyWithAHugePublicExponentIsRefused()
        {
            RSAParameters honest = Key4096.ExportParameters(true);
            byte[] der = new RsaPrivateKeyStructure(new BigInteger(1, honest.Modulus), OddOfBits(4000), new BigInteger(1, honest.D), new BigInteger(1, honest.P), new BigInteger(1, honest.Q), new BigInteger(1, honest.DP), new BigInteger(1, honest.DQ), new BigInteger(1, honest.InverseQ)).GetDerEncoded();

            Refused(Pem("RSA PRIVATE KEY", der));
        }

        // ---- the public exponent, on verify

        [Test]
        public void AVerifyWithAHugePublicExponentIsRefusedAtOnce()
        {
            BigInteger n = Modulus4096();
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, OddOfBits(4095)).GetDerEncoded());

            Refused(pem, "verify");
            Assert.That(Say.Debug[0], Does.Contain("failed to import public key"));
        }

        [Test]
        public void AnExponentOfSixtyFiveBitsOrAnEvenOneIsRefused()
        {
            BigInteger n = Modulus4096();
            Refused(Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, OddOfBits(65)).GetDerEncoded()), "verify");
            Say.Debug.Clear();
            Refused(Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, OddOfBits(30).ClearBit(0)).GetDerEncoded()), "verify");
        }

        // ---- honest keys of every form still work

        [TestCase(1024)]
        [TestCase(2048)]
        [TestCase(4096)]
        public void AnHonestKeyInEveryFormSignsAndVerifies(int bits)
        {
            RSA key = bits == 1024 ? Key1024 : bits == 2048 ? Key2048 : Key4096;
            LSLSystemAPI api = Api();
            now += 60_000;

            foreach (string priv in new[] { key.ExportRSAPrivateKeyPem(), key.ExportPkcs8PrivateKeyPem() })
            {
                now += 60_000;
                string signature = api.llSignRSA(priv, "message", "sha256");
                Assert.That(signature, Is.Not.Empty, bits + "-bit key: " + string.Join("|", Say.Debug));
                Assert.That(key.VerifyData(Encoding.UTF8.GetBytes("message"), Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), Is.True);
                foreach (string pub in new[] { key.ExportSubjectPublicKeyInfoPem(), key.ExportRSAPublicKeyPem() })
                {
                    now += 60_000;
                    Assert.That(api.llVerifyRSA(pub, "message", signature, "sha256"), Is.EqualTo(1));
                }
            }
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase(3)]
        [TestCase(17)]
        public void AKeyWithASmallPublicExponentSignsAndVerifies(int exponent)
        {
            RsaKeyPairGenerator generator = new RsaKeyPairGenerator();
            generator.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(exponent), Rng, 2048, 25));
            AsymmetricCipherKeyPair pair = generator.GenerateKeyPair();
            string priv = Pem("RSA PRIVATE KEY", PrivateKeyInfoFactory.CreatePrivateKeyInfo(pair.Private).ParsePrivateKey().GetDerEncoded());
            string pub = Pem("PUBLIC KEY", SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(pair.Public).GetDerEncoded());
            LSLSystemAPI api = Api();

            string signature = api.llSignRSA(priv, "message", "sha256");

            Assert.That(signature, Is.Not.Empty, string.Join("|", Say.Debug));
            Assert.That(api.llVerifyRSA(pub, "message", signature, "sha256"), Is.EqualTo(1));
        }

        [Test]
        public void TheLargestExponentTheBoundAllowsStillVerifies()
        {
            // 2^64 - 1 is odd and of 64 bits: a signature is checked with it (it is not one an honest signer made, so the answer is false, and quickly).
            RSAParameters honest = Key2048.ExportParameters(false);
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(new BigInteger(1, honest.Modulus), BigInteger.One.ShiftLeft(64).Subtract(BigInteger.One)).GetDerEncoded());
            LSLSystemAPI api = Api();

            // no bound on the wall time: the bound on the exponent (64 bits) is what keeps the work small, and the refusals above assert that a key outside it never reaches the library
            Assert.That(api.llVerifyRSA(pem, "message", Convert.ToBase64String(Key2048.SignData(new byte[] { 1 }, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)), "sha256"), Is.Zero);
            Assert.That(Say.Debug, Is.Empty, "a valid key, a signature that does not verify");
        }

        // ---- the rate limit

        private int SignsUntilRefused(LSLSystemAPI api, string pem, int most)
        {
            int ok = 0;
            for (int i = 0; i < most; i++)
            {
                Say.Debug.Clear();
                if (api.llSignRSA(pem, "m", "sha256").Length == 0)
                {
                    Assert.That(Say.Debug, Has.Count.EqualTo(1));
                    Assert.That(Say.Debug[0], Does.Contain("too many"), "the refusal says why");
                    return ok;
                }
                ok++;
            }
            return ok;
        }

        [Test]
        public void AnOwnerWhoSignsInALoopIsHeldToAFractionOfTheScriptThread()
        {
            NominalCharges();
            LSLSystemAPI api = Api();
            string pem = Key4096.ExportRSAPrivateKeyPem();

            int burst = SignsUntilRefused(api, pem, 12);

            Assert.That(burst, Is.InRange(1, 10), "a burst of a few honest 4096-bit signatures (about 270 ms each), then refused with the clock still");
            now += 1_000;
            int perSecond = SignsUntilRefused(api, pem, 12);
            Assert.That(perSecond, Is.InRange(1, 2), "a second later about one more: no more than a quarter of a script thread, sustained");

            now += 60_000;
            Assert.That(SignsUntilRefused(api, pem, 12), Is.EqualTo(burst), "and the allowance is back in full after a minute");
        }

        [Test]
        public void ASmallerKeyCostsLessSoItSignsMoreOften()
        {
            NominalCharges();
            LSLSystemAPI api = Api();

            int big = SignsUntilRefused(api, Key4096.ExportRSAPrivateKeyPem(), 20);
            now += 60_000;
            int small = SignsUntilRefused(api, Key2048.ExportRSAPrivateKeyPem(), 200);

            Assert.That(small, Is.GreaterThan(big * 4), "a 2048-bit private operation is about an eighth of a 4096-bit one");
        }

        [Test]
        public void AnotherOwnerHasAnAllowanceOfItsOwn()
        {
            NominalCharges();
            LSLSystemAPI first = Api();
            LSLSystemAPI second = ApiOf(LibreMetaverse.UUID.Random());
            string pem = Key2048.ExportRSAPrivateKeyPem();

            int firstBurst = SignsUntilRefused(first, pem, 200);

            Assert.That(firstBurst, Is.GreaterThan(0));
            now += 2_000;   // the first owner's burst was all of the region's (a ceiling of a second's burst); a moment later the second has its own cap and share
            Assert.That(SignsUntilRefused(second, pem, 200), Is.GreaterThan(0), "the second owner is not held back by the first");
        }

        [Test]
        public void TwentyOwnersAtOnceShareTheCeilingsBurstAndDebtNotTwentyBursts()
        {
            NominalCharges();
            string pem = Key4096.ExportRSAPrivateKeyPem();
            int total = 0;
            for (int i = 0; i < 20; i++)
                total += SignsUntilRefused(ApiOf(LibreMetaverse.UUID.Random()), pem, 2);

            Assert.That(total, Is.InRange(10, 12), "the region's burst and its debt are three seconds of half a thread (eleven 4096-bit calls), however many owners ask");
        }

        [Test]
        public void TwentyOwnersAskingAtTheirOwnSharesAreAllServed()
        {
            NominalCharges();
            string pub = Key2048.ExportSubjectPublicKeyInfoPem();
            string signature = Api().llSignRSA(Key2048.ExportRSAPrivateKeyPem(), "m", "sha256");
            LSLSystemAPI[] owners = Enumerable.Range(0, 20).Select(_ => ApiOf(LibreMetaverse.UUID.Random())).ToArray();
            now += 100_000;

            int asked = 0, served = 0;
            for (int round = 0; round < 5; round++)
            {
                now += 3_000;   // 20 owners, a 2048-bit call each every three seconds: 11 ms a second each, under their own shares of 30, 230 ms a second together, under the ceiling
                foreach (LSLSystemAPI owner in owners)
                {
                    asked++;
                    served += owner.llVerifyRSA(pub, "m", signature, "sha256");
                }
            }

            Assert.That(served, Is.EqualTo(asked));
        }

        [Test]
        public void VerifyingIsRateLimitedToo()
        {
            NominalCharges();
            LSLSystemAPI api = Api();
            string signature = api.llSignRSA(Key1024.ExportRSAPrivateKeyPem(), "m", "sha256");
            string pub = Key1024.ExportSubjectPublicKeyInfoPem();
            now += 60_000;
            Say.Debug.Clear();

            int ok = 0;
            for (int i = 0; i < 100000 && Say.Debug.Count == 0; i++)
                ok += api.llVerifyRSA(pub, "m", signature, "sha256");

            Assert.That(Say.Debug, Has.Count.EqualTo(1), "a loop of verifies is stopped");
            Assert.That(Say.Debug[0], Does.Contain("too many"));
            Assert.That(ok, Is.GreaterThan(50), "a 1024-bit verify costs a sixty-fourth of a 4096-bit one: many fit in the allowance");
        }

        // ---- the re-verification: a refused call is cheap, and owners within their allowance cannot starve another

        [Test]
        public void ACallRefusedForTheAllowanceDoesNotRunTheKeyCheck()
        {
            LSLSystemAPI api = Api();
            string priv = Key4096.ExportRSAPrivateKeyPem();
            string pub = Key4096.ExportSubjectPublicKeyInfoPem();
            string signature = api.llSignRSA(priv, "m", "sha256");
            int guard = 0;
            while (api.llVerifyRSA(pub, "m", signature, "sha256") == 1 && ++guard < 50) { }
            Assert.That(guard, Is.LessThan(50), "the allowance runs out");

            Say.Debug.Clear();
            int made = api.RsaLibraryKeysMade;
            Assert.That(made, Is.GreaterThan(0), "the setup: the calls that were allowed made the library's key");
            for (int i = 0; i < 50; i++)
            {
                Assert.That(api.llVerifyRSA(pub, "m", signature, "sha256"), Is.Zero);
                Assert.That(api.llSignRSA(priv, "m", "sha256"), Is.Empty);
            }

            Assert.That(Say.Debug, Has.Count.EqualTo(100));
            Assert.That(Say.Debug, Has.All.Contain("too many"));
            // the work and not the time: the library's check of a 4096-bit modulus (about 130 ms, 13 seconds for these 100 calls) must not run for a refused call, and the count of the keys it was made for says so
            Assert.That(api.RsaLibraryKeysMade, Is.EqualTo(made), "100 refused calls made no library key");
        }

        [Test]
        public void AKeyTheLibraryRefusesQuicklyIsNotChargedAgainstTheAllowance()
        {
            // An odd 4096-bit modulus with the small factor 3: the structure is right, the library refuses it in a fraction of a millisecond.
            BigInteger n = new BigInteger(4094, Rng).SetBit(4093).SetBit(0).Multiply(BigInteger.Three);
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, BigInteger.ValueOf(65537)).GetDerEncoded());
            LSLSystemAPI api = Api();

            for (int i = 0; i < 100; i++)
            {
                Say.Debug.Clear();
                Assert.That(api.llVerifyRSA(pem, "m", Convert.ToBase64String(new byte[512]), "sha256"), Is.Zero);
                Assert.That(Say.Debug, Has.Count.EqualTo(1));
                Assert.That(Say.Debug[0], Does.Contain("failed to import public key"), "call " + i + ": a key that is refused is not a call that used the allowance");
            }
        }

        [Test]
        public void ThreeOwnersLoopingAtTheirAllowanceDoNotStarveAnHonestFourth()
        {
            NominalCharges();
            string pub = Key2048.ExportSubjectPublicKeyInfoPem();
            LSLSystemAPI victim = Api();
            string signature = victim.llSignRSA(Key2048.ExportRSAPrivateKeyPem(), "m", "sha256");
            LSLSystemAPI[] hogs = { ApiOf(LibreMetaverse.UUID.Random()), ApiOf(LibreMetaverse.UUID.Random()), ApiOf(LibreMetaverse.UUID.Random()) };
            int honest = 0, honestTrue = 0;
            for (int second = 0; second < 10; second++)
            {
                now += 1_000;
                foreach (LSLSystemAPI hog in hogs)
                    for (int k = 0; k < 40; k++)
                        hog.llVerifyRSA(pub, "m", signature, "sha256");
                if (second >= 3 && second % 2 == 1)   // after the opening burst, which the hogs take whole
                {
                    honest++;
                    honestTrue += victim.llVerifyRSA(pub, "m", signature, "sha256");
                }
            }

            // Every call is charged its estimate (NominalCharges), so the ceiling never runs into a debt a busy machine made, and the honest owner is served every time.
            Assert.That(honest, Is.EqualTo(4));
            Assert.That(honestTrue, Is.EqualTo(honest), "an owner asking at a modest rate is served whatever the others do (0 of 20 before the shares)");
        }

        // ---- round 2: the charge is the time it took, a hard ceiling over the shares, the many cheap refusals

        [TestCase(512)]
        [TestCase(768)]
        [TestCase(1024)]
        public void APrimeModulusIsChargedTheTimeTheLibraryTookNotTheEstimate(int bits)
        {
            // The library refuses a prime modulus only after its primality work: 42 ms at 512 bits against an estimate of 1 ms. An owner's allowance must be spent in real thread time.
            BigInteger n = BigInteger.ProbablePrime(bits, Rng);
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, BigInteger.ValueOf(65537)).GetDerEncoded());
            string signature = Convert.ToBase64String(n.ShiftRight(1).ToByteArrayUnsigned());
            LSLSystemAPI api = Api();
            api.llVerifyRSA(pem, "m", signature, "sha256");   // the library is warm
            now += 100_000;
            Say.Debug.Clear();

            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < 300; i++)
                api.llVerifyRSA(pem, "m", signature, "sha256");
            long took = sw.ElapsedMilliseconds;

            Assert.That(Say.Debug.Count(m => m.Contains("too many")), Is.GreaterThan(0), "the loop is stopped");
            Assert.That(took, Is.LessThan(1000 + 400), "an owner's cap is a second of thread time (and the allowance of one call over it), whatever the estimate of the call: it took " + took + " ms");
        }

        [Test]
        public void TenThousandCallsWithAKeyTheLibraryRefusesAtOnceAreLimited()
        {
            BigInteger n = new BigInteger(2046, Rng).SetBit(2045).SetBit(0).Multiply(BigInteger.Three);   // an odd modulus with the small factor 3
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, BigInteger.ValueOf(65537)).GetDerEncoded());
            LSLSystemAPI api = Api();
            string signature = Convert.ToBase64String(new byte[256]);
            api.llVerifyRSA(pem, "m", signature, "sha256");
            now += 100_000;
            Say.Debug.Clear();

            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < 10_000; i++)
                api.llVerifyRSA(pem, "m", signature, "sha256");

            Assert.That(Say.Debug.Count(m => m.Contains("too many")), Is.GreaterThan(0), "not every one of 10,000 calls got through: each is charged the time it took, 0.1 ms at least");
            Assert.That(Say.Debug.Count(m => m.Contains("failed to import public key")), Is.GreaterThan(100), "and the first are answered as before");
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(10_000));
        }

        private int ServedInASecondOfCalls(LSLSystemAPI[] owners, string pub, string signature, int attempts)
        {
            int served = 0;
            foreach (LSLSystemAPI owner in owners)
                for (int k = 0; k < attempts; k++)
                    served += owner.llVerifyRSA(pub, "m", signature, "sha256");
            return served;
        }

        [Test]
        public void FortyOwnersAtTheirOwnSharesCannotExceedTheRegionsCeiling()
        {
            NominalCharges();
            string pub = Key2048.ExportSubjectPublicKeyInfoPem();
            string signature = Api().llSignRSA(Key2048.ExportRSAPrivateKeyPem(), "m", "sha256");
            LSLSystemAPI[] owners = Enumerable.Range(0, 40).Select(_ => ApiOf(LibreMetaverse.UUID.Random())).ToArray();
            now += 100_000;

            int served = 0;
            for (int second = 0; second < 10; second++)
            {
                now += 1_000;
                served += ServedInASecondOfCalls(owners, pub, signature, 3);
            }

            double charged = served * LSLSystemAPI.RsaCostMs(2048);
            Assert.That(charged, Is.LessThanOrEqualTo(1000 + 2000 + 500 * 10 + LSLSystemAPI.RsaCostMs(2048)), "at most half a script thread over ten seconds (500 ms a second, a burst of one second and a debt of two): " + served + " calls");
            Assert.That(served, Is.GreaterThan(100), "and it is used");

            Say.Debug.Clear();
            LSLSystemAPI late = ApiOf(LibreMetaverse.UUID.Random());
            Assert.That(late.llVerifyRSA(pub, "m", signature, "sha256"), Is.EqualTo(1), "a quiet owner's own share is honoured at the ceiling too (it goes into the ceiling's debt)");
        }

        [Test]
        public void AnHonestOwnerAtALowRateIsServedWhileAFewOthersHog()
        {
            NominalCharges();
            string pub = Key2048.ExportSubjectPublicKeyInfoPem();
            LSLSystemAPI honest = Api();
            string signature = honest.llSignRSA(Key2048.ExportRSAPrivateKeyPem(), "m", "sha256");
            LSLSystemAPI[] hogs = Enumerable.Range(0, 3).Select(_ => ApiOf(LibreMetaverse.UUID.Random())).ToArray();
            int asked = 0, served = 0;
            for (int second = 0; second < 20; second++)
            {
                now += 1_000;
                ServedInASecondOfCalls(hogs, pub, signature, 20);
                if (second % 3 == 2)
                {
                    asked++;
                    served += honest.llVerifyRSA(pub, "m", signature, "sha256");
                }
            }

            Assert.That(served, Is.EqualTo(asked), "an owner asking at a low rate is served every time (every call is charged its estimate: NominalCharges)");
        }

        [TestCase(3)]
        [TestCase(20)]
        [TestCase(40)]
        public void AnHonestOwnersFirstCallIsServedWhileHogsTakeSmallBites(int hogCount)
        {
            NominalCharges();
            string pub = Key4096.ExportSubjectPublicKeyInfoPem();
            LSLSystemAPI honest = Api();
            string signature = honest.llSignRSA(Key4096.ExportRSAPrivateKeyPem(), "m", "sha256");
            string smallPub = Key1024.ExportSubjectPublicKeyInfoPem();
            string smallSignature = Convert.ToBase64String(Key1024.SignData(new byte[] { (byte)'m' }, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            LSLSystemAPI[] hogs = Enumerable.Range(0, hogCount).Select(_ => ApiOf(LibreMetaverse.UUID.Random())).ToArray();
            now += 60_000;   // the honest owner has been quiet

            for (int step = 0; step < 30; step++)   // 100 ms steps, 3 s, every hog asks three times a step
            {
                now += 100;
                foreach (LSLSystemAPI hog in hogs)
                    for (int k = 0; k < 3; k++)
                        hog.llVerifyRSA(smallPub, "m", smallSignature, "sha256");
            }

            Say.Debug.Clear();
            Assert.That(honest.llVerifyRSA(pub, "m", signature, "sha256"), Is.EqualTo(1), hogCount + " hogs with 1024-bit calls: " + string.Join("|", Say.Debug));
        }

        [TestCase(40)]
        [TestCase(100)]
        public void ManyOwnersLoopingWithPrimeModuliStayUnderTheCeilingPlusItsBursts(int owners)
        {
            BigInteger n = BigInteger.ProbablePrime(768, Rng);
            string pem = Pem("RSA PUBLIC KEY", new RsaPublicKeyStructure(n, BigInteger.ValueOf(65537)).GetDerEncoded());
            string signature = Convert.ToBase64String(n.ShiftRight(1).ToByteArrayUnsigned());
            LSLSystemAPI[] apis = Enumerable.Range(0, owners).Select(_ => ApiOf(LibreMetaverse.UUID.Random())).ToArray();
            apis[0].llVerifyRSA(pem, "m", signature, "sha256");
            now += 100_000;

            Stopwatch sw = Stopwatch.StartNew();
            for (int second = 0; second < 5; second++)
            {
                now += 1_000;
                foreach (LSLSystemAPI api in apis)
                    for (int k = 0; k < 400; k++)
                    {
                        int before = Say.Debug.Count;
                        api.llVerifyRSA(pem, "m", signature, "sha256");
                        if (Say.Debug.Count > before && Say.Debug[Say.Debug.Count - 1].Contains("too many"))
                            break;
                    }
            }

            // 5 s at 500 ms a second, the burst of 1 s, a debt of 1 s, and a call or two over (each is charged the time it took, so the sum of the charges is the thread time).
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(5 * 500 + 1000 + 2000 + 1000), owners + " owners: " + sw.ElapsedMilliseconds + " ms of real thread time");
        }
    }
}
