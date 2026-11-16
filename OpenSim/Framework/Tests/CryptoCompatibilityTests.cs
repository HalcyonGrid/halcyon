using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using NUnit.Framework;
using InWorldz.JWT;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// The framework moved off the obsolete .NET Framework crypto classes. What those classes wrote is still
    /// read by running grids, so these tests keep the old implementations as the reference.
    /// </summary>
    [TestFixture]
    public class CryptoCompatibilityTests
    {
        private static readonly byte[] Salt = Encoding.ASCII.GetBytes("pRuf5YaSp3y7");

#pragma warning disable SYSLIB0022, SYSLIB0060 // The obsolete types are the reference being compared against.
        private static byte[] LegacyEncrypt(byte[] plainText, string secret)
        {
            using var derive = new Rfc2898DeriveBytes(secret, Salt);
            using var rijndael = new RijndaelManaged();
            rijndael.Key = derive.GetBytes(rijndael.KeySize / 8);
            using var ms = new MemoryStream();
            ms.Write(BitConverter.GetBytes(rijndael.IV.Length), 0, sizeof(int));
            ms.Write(rijndael.IV, 0, rijndael.IV.Length);
            using (var cs = new CryptoStream(ms, rijndael.CreateEncryptor(rijndael.Key, rijndael.IV), CryptoStreamMode.Write, leaveOpen: true))
            {
                cs.Write(plainText, 0, plainText.Length);
            }
            return ms.ToArray();
        }

        [Test]
        public void Pbkdf2MatchesTheOldConstructor()
        {
            using var derive = new Rfc2898DeriveBytes("some secret", Salt);
            byte[] old = derive.GetBytes(512);
            byte[] now = Rfc2898DeriveBytes.Pbkdf2("some secret", Salt, 1000, HashAlgorithmName.SHA1, 512);
            Assert.That(now, Is.EqualTo(old));
        }
#pragma warning restore SYSLIB0022, SYSLIB0060

        [Test]
        public void DecryptReadsWhatRijndaelManagedWrote()
        {
            byte[] plain = Encoding.UTF8.GetBytes("a message long enough to span more than one AES block");
            byte[] legacy = LegacyEncrypt(plain, "grid secret");
            Assert.That(Crypto.DecryptBytesAES(legacy, "grid secret"), Is.EqualTo(plain));
        }

        [Test]
        public void RoundTrip()
        {
            byte[] plain = { 1, 2, 3, 4, 5 };
            byte[] cipher = Crypto.EncryptBytesAES(plain, "secret");
            Assert.That(cipher, Is.Not.EqualTo(plain));
            Assert.That(Crypto.DecryptBytesAES(cipher, "secret"), Is.EqualTo(plain));
        }

        [Test]
        public void Sha1HashesAreTheKnownDigests()
        {
            // FIPS 180 test vector for "abc".
            Assert.That(Util.SHA1Hash("abc"), Is.EqualTo("A9993E364706816ABA3E25717850C26C9CD0D89D"));
            Assert.That(Util.SHA1Hash(Encoding.ASCII.GetBytes("abc")), Is.EqualTo("A9993E364706816ABA3E25717850C26C9CD0D89D"));
        }

        [Test]
        public void ChallengesAre128HexCharactersAndDiffer()
        {
            string a = RemoteDigestChallenge();
            Assert.That(a, Has.Length.EqualTo(128));
            Assert.That(a, Does.Match("^[0-9A-Fa-f]{128}$"));
            Assert.That(RemoteDigestChallenge(), Is.Not.EqualTo(a));
        }

        private static string RemoteDigestChallenge()
        {
            return (string)typeof(Crypto).Assembly.GetType("OpenSim.Framework.RemoteDigest")
                .GetMethod("GenerateChallenge")
                .Invoke(null, null);
        }

        [Test]
        public void JwtSignaturesRoundTripThroughCertificateFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "halcyon-jwt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                string pfx = Path.Combine(dir, "private.pfx");
                string crt = Path.Combine(dir, "public.crt");
                File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx));
                File.WriteAllBytes(crt, cert.Export(X509ContentType.Cert));

                var signer = new JWTSignatureUtil(privateKeyPath: pfx);
                var verifier = new JWTSignatureUtil(publicKeyPath: crt);

                string signature = signer.Sign("header.payload");
                Assert.That(verifier.Verify("header.payload", signature), Is.True);
                Assert.That(verifier.Verify("header.tampered", signature), Is.False);

                // The signature is PKCS#1 v1.5 over SHA-256, which is what the old RSACryptoServiceProvider call produced.
                Assert.That(rsa.VerifyData(Encoding.UTF8.GetBytes("header.payload"), Convert.FromBase64String(signature),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), Is.True);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
