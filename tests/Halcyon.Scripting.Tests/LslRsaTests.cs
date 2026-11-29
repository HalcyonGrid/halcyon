using System;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSignRSA</c> and <c>llVerifyRSA</c> of handoff brief 105 batch S1-2: signatures that .NET's own RSA verifies (and the other way round) for the digests it has, a SHA-224 round trip, the key
    /// size bound, and the failure messages. Through the real compiler and VM where a script can carry the key (a PEM on one line: "Whitespace and newlines are ignored").
    /// </summary>
    [TestFixture]
    public class LslRsaTests : LslGapFixture
    {
        private static readonly RSA Key2048 = RSA.Create(2048);
        private static string PrivatePkcs1 = Key2048.ExportRSAPrivateKeyPem();
        private static string PrivatePkcs8 = Key2048.ExportPkcs8PrivateKeyPem();
        private static string PublicSpki = Key2048.ExportSubjectPublicKeyInfoPem();
        private static string PublicPkcs1 = Key2048.ExportRSAPublicKeyPem();

        private LSLSystemAPI Api()
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            return ApiFor(host);
        }

        private static string OneLine(string pem)
        {
            return pem.Replace("\r", "").Replace("\n", "");
        }

        private static HashAlgorithmName Net(string algorithm)
        {
            return new HashAlgorithmName(algorithm.ToUpperInvariant());
        }

        [Test]
        public void TheCallsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { state_entry() { string s = llSignRSA(\"k\", \"m\", \"sha256\"); integer i = llVerifyRSA(\"k\", \"m\", s, \"sha256\"); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llSignRSA(\"k\", \"m\"); } }"), Is.False, "three arguments");
            Assert.That(Compiles("default { state_entry() { integer i = llSignRSA(\"k\", \"m\", \"sha1\"); } }"), Is.False, "a string");
            Assert.That(Compiles("default { state_entry() { llVerifyRSA(\"k\", \"m\", \"s\"); } }"), Is.False, "four arguments");
        }

        [TestCase("sha1")]
        [TestCase("sha256")]
        [TestCase("sha384")]
        [TestCase("sha512")]
        public void ASignatureIsOneDotNetsRsaVerifiesAndTheOtherWayRound(string algorithm)
        {
            LSLSystemAPI api = Api();
            string signature = api.llSignRSA(PrivatePkcs1, "Hello, Avatar!", algorithm);

            Assert.That(signature, Is.Not.Empty);
            Assert.That(Key2048.VerifyData(Encoding.UTF8.GetBytes("Hello, Avatar!"), Convert.FromBase64String(signature), Net(algorithm), RSASignaturePadding.Pkcs1), Is.True);

            byte[] theirs = Key2048.SignData(Encoding.UTF8.GetBytes("Hello, Avatar!"), Net(algorithm), RSASignaturePadding.Pkcs1);
            Assert.That(api.llVerifyRSA(PublicSpki, "Hello, Avatar!", Convert.ToBase64String(theirs), algorithm), Is.EqualTo(1));
            Assert.That(api.llVerifyRSA(PublicSpki, "Hello, Avatar?", Convert.ToBase64String(theirs), algorithm), Is.Zero, "another message");
        }

        [Test]
        public void Sha224RoundTripsAndIsNotTheSameAsSha256()
        {
            LSLSystemAPI api = Api();
            string s224 = api.llSignRSA(PrivatePkcs8, "message", "sha224");

            Assert.That(s224, Is.Not.Empty);
            Assert.That(api.llVerifyRSA(PublicPkcs1, "message", s224, "sha224"), Is.EqualTo(1));
            Assert.That(api.llVerifyRSA(PublicPkcs1, "message", s224, "sha256"), Is.Zero);
        }

        [Test]
        public void EveryKeyFormIsReadAndTheTextMayHaveItsLinesBrokenOrJoined()
        {
            LSLSystemAPI api = Api();
            string signature = api.llSignRSA(PrivatePkcs1, "m", "sha256");

            Assert.That(api.llSignRSA(PrivatePkcs8, "m", "sha256"), Is.EqualTo(signature), "PKCS#1 version 1.5 signatures are deterministic: the same key in the other form");
            Assert.That(api.llSignRSA(OneLine(PrivatePkcs1), "m", "sha256"), Is.EqualTo(signature), "on one line");
            Assert.That(api.llVerifyRSA(PublicSpki, "m", signature, "sha256"), Is.EqualTo(1));
            Assert.That(api.llVerifyRSA(PublicPkcs1, "m", signature, "sha256"), Is.EqualTo(1));
            Assert.That(api.llVerifyRSA(OneLine(PublicSpki), "m", signature, "sha256"), Is.EqualTo(1));
            Assert.That(api.llVerifyRSA(PublicSpki, "m", signature.Substring(0, 40) + "\n " + signature.Substring(40), "sha256"), Is.EqualTo(1), "a signature broken over lines");
            Assert.That(api.llVerifyRSA(PublicSpki, "m", signature.TrimEnd('='), "sha256"), Is.EqualTo(1), "an unpadded one");
        }

        [Test]
        public void TheMessageIsItsUtf8Bytes()
        {
            LSLSystemAPI api = Api();
            string signature = api.llSignRSA(PrivatePkcs1, "café \U0001F600", "sha256");

            Assert.That(Key2048.VerifyData(Encoding.UTF8.GetBytes("café \U0001F600"), Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), Is.True);
        }

        [Test]
        public void AScriptCanSignAndVerifyThroughTheCompiler()
        {
            string source = "string s; integer ok; integer bad; default { state_entry() { s = llSignRSA(\"" + OneLine(PrivatePkcs1) + "\", \"Hello, Avatar!\", \"sha1\"); " +
                "ok = llVerifyRSA(\"" + OneLine(PublicSpki) + "\", \"Hello, Avatar!\", s, \"sha1\"); bad = llVerifyRSA(\"" + OneLine(PublicSpki) + "\", \"Hello\", s, \"sha1\"); } }";
            object[] g = Run(source).ScriptState.Globals;

            Assert.That(g[1], Is.EqualTo(1));
            Assert.That(g[2], Is.Zero);
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay");
        }

        [Test]
        public void AlgorithmNamesAreReadWhateverTheirCase()
        {
            LSLSystemAPI api = Api();
            Assert.That(api.llSignRSA(PrivatePkcs1, "m", "SHA256"), Is.EqualTo(api.llSignRSA(PrivatePkcs1, "m", "sha256")));
        }

        [Test]
        public void AnAlgorithmThatIsNotOneOfTheFiveIsAMessageAndNothing()
        {
            LSLSystemAPI api = Api();

            Assert.That(api.llSignRSA(PrivatePkcs1, "m", "md5"), Is.Empty);
            Assert.That(api.llVerifyRSA(PublicSpki, "m", "AAAA", "sha3"), Is.Zero);
            Assert.That(Say.Debug, Has.Count.EqualTo(2));
            Assert.That(Say.Debug[0], Is.EqualTo("llSignRSA valid algorithms are: sha1, sha224, sha256, sha384, sha512"));
            Assert.That(Say.Debug[1], Is.EqualTo("llVerifyRSA valid algorithms are: sha1, sha224, sha256, sha384, sha512"));
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("MIIEvQIBADANBgkqhkiG9w0B")]
        [TestCase("-----BEGIN RSA PRIVATE KEY-----!!!not base64!!!-----END RSA PRIVATE KEY-----")]
        [TestCase("-----BEGIN RSA PRIVATE KEY-----AAAA-----END RSA PRIVATE KEY-----")]
        [TestCase("-----BEGIN CERTIFICATE-----AAAA-----END CERTIFICATE-----")]
        public void AKeyThatIsNotAPrivateKeyIsAMessageAndABlank(string key)
        {
            LSLSystemAPI api = Api();

            Assert.That(api.llSignRSA(key, "m", "sha256"), Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llSignRSA: failed to import key"));
        }

        [Test]
        public void APublicKeyIsNotAPrivateKeyAndTheOtherWayRound()
        {
            LSLSystemAPI api = Api();

            Assert.That(api.llSignRSA(PublicSpki, "m", "sha256"), Is.Empty, "a public key cannot sign");
            Assert.That(api.llVerifyRSA(PrivatePkcs1, "m", "AAAA", "sha256"), Is.Zero, "the private key is not accepted as the public one");
            Assert.That(Say.Debug, Has.Count.EqualTo(2));
            Assert.That(Say.Debug[1], Is.EqualTo("llVerifyRSA: failed to import public key"));
        }

        [TestCase("")]
        [TestCase("not base64 at all!")]
        [TestCase("AAAA")]
        public void ASignatureThatIsNotOneIsFalseAndQuiet(string signature)
        {
            LSLSystemAPI api = Api();

            Assert.That(api.llVerifyRSA(PublicSpki, "m", signature, "sha256"), Is.Zero);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AKeyLargerThanFourThousandNinetySixBitsIsRefusedBeforeAnyArithmetic()
        {
            // A public key with an 8192-bit modulus (not a real key: the size is all that is looked at, but the library checks a modulus for small factors, so draw until one passes).
            Random random = new Random(1);
            using RSA big = RSA.Create();
            for (int attempt = 0; ; attempt++)
            {
                byte[] modulus = new byte[1024];
                random.NextBytes(modulus);
                modulus[0] |= 0x80;
                modulus[modulus.Length - 1] |= 1;
                big.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = new byte[] { 1, 0, 1 } });
                try { Org.BouncyCastle.Security.PublicKeyFactory.CreateKey(big.ExportSubjectPublicKeyInfo()); break; }
                catch (ArgumentException) { Assert.That(attempt, Is.LessThan(500), "a modulus without a small factor turns up"); }
            }
            LSLSystemAPI api = Api();

            Assert.That(api.llVerifyRSA(big.ExportSubjectPublicKeyInfoPem(), "m", Convert.ToBase64String(new byte[1024]), "sha256"), Is.Zero);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("larger than 4096 bits"));
        }

        [Test]
        public void ARunawayPemIsRefusedWithoutBeingParsed()
        {
            LSLSystemAPI api = Api();
            string huge = "-----BEGIN RSA PRIVATE KEY-----" + new string('A', 1_000_000) + "-----END RSA PRIVATE KEY-----";

            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(api.llSignRSA(huge, "m", "sha256"), Is.Empty);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(500));
        }

        [Test]
        public void AKeyTooSmallForTheDigestIsAMessageNotACrash()
        {
            using RSA tiny = RSA.Create(512);
            LSLSystemAPI api = Api();

            Assert.DoesNotThrow(() => api.llSignRSA(tiny.ExportRSAPrivateKeyPem(), "m", "sha512"));
        }

        [Test]
        public void AnEmptyMessageSigns()
        {
            LSLSystemAPI api = Api();
            string signature = api.llSignRSA(PrivatePkcs1, "", "sha256");

            Assert.That(signature, Is.Not.Empty);
            Assert.That(api.llVerifyRSA(PublicSpki, "", signature, "sha256"), Is.EqualTo(1));
        }
    }
}
