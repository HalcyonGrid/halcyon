// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace Halcyon.Scripting
{
    /// <summary>
    /// <c>llSignRSA</c> and <c>llVerifyRSA</c> of handoff brief 105 batch S1-2 (docs/lsl-coverage.md): RSA signatures (PKCS#1 version 1.5, with the digest named) over the UTF-8 bytes of the
    /// message, from a PEM key the script holds, through BouncyCastle (<c>BouncyCastle.Cryptography</c>, the one the grid's password hashing already uses: released 2026-07-30 and actively maintained,
    /// the .NET RSA class has no SHA-224). The key is bounded (<see cref="MaxKeyBits"/>), the PEM text is bounded, nothing is logged, and a failure is a fixed message and an empty result.
    /// The call is synchronous on the script thread, so its cost is bounded three ways: a key whose parts are larger than an honest key's (the CRT parts, the private exponent, a public exponent of more than
    /// <see cref="MaxExponentBits"/> bits) is refused before any big-integer work (<see cref="PrivateKeyParts"/>), a call with an honest key costs at most about 0.3 s (a 4096-bit key: the library's check of the modulus is most of it, a verification included), and the operations
    /// an owner and a region may ask for are rate limited by that cost (<see cref="ScriptRegionLimits.TryTakeThreadTime"/>).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The largest RSA modulus either function takes (bits) and the smallest. A key outside them is refused before any arithmetic: a 16384-bit private operation would hold a script thread for seconds.</summary>
        internal const int MaxKeyBits = 4096;
        internal const int MinKeyBits = 512;

        /// <summary>The longest public exponent either function takes (bits). Honest keys use 3, 17 or 65537; a longer one is a bigger exponentiation for the verifier and proves nothing.</summary>
        internal const int MaxExponentBits = 64;

        private const int MaxPemChars = 16384;
        private const int MaxSignatureChars = 2 * MaxKeyBits / 8 * 4 / 3 + 16;

        private static readonly Regex PemBlock = new Regex(@"-----BEGIN ([A-Z ]+)-----(.*?)-----END \1-----", RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private static IDigest DigestFor(string algorithm)
        {
            switch ((algorithm ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "sha1": return new Sha1Digest();
                case "sha224": return new Sha224Digest();
                case "sha256": return new Sha256Digest();
                case "sha384": return new Sha384Digest();
                case "sha512": return new Sha512Digest();
                default: return null;
            }
        }

        /// <summary>The DER bytes inside one PEM block of one of the allowed types, or null: whitespace and line breaks in the body are ignored, the label has to be there.</summary>
        private static byte[] PemBody(string pem, string[] labels, out string label)
        {
            label = null;
            if (string.IsNullOrEmpty(pem) || pem.Length > MaxPemChars)
                return null;
            try
            {
                Match m = PemBlock.Match(pem);
                if (!m.Success)
                    return null;
                label = m.Groups[1].Value;
                if (Array.IndexOf(labels, label) < 0)
                    return null;
                string body = Regex.Replace(m.Groups[2].Value, @"\s+", string.Empty);
                return Convert.FromBase64String(body);
            }
            catch (Exception)   // not base64, or the match took too long
            {
                return null;
            }
        }

        private static bool IsRsaKeyAlgorithm(AlgorithmIdentifier algorithm)
        {
            return algorithm != null && (algorithm.Algorithm.Equals(PkcsObjectIdentifiers.RsaEncryption) || algorithm.Algorithm.Equals(PkcsObjectIdentifiers.IdRsassaPss));
        }

        /// <summary>A public exponent a verifier is asked to use: odd, at least 3, at most <see cref="MaxExponentBits"/> bits and smaller than the modulus.</summary>
        internal static bool PublicExponentAllowed(BigInteger modulus, BigInteger exponent)
        {
            return exponent.BitLength <= MaxExponentBits && exponent.TestBit(0) && exponent.CompareTo(BigInteger.Two) > 0 && exponent.CompareTo(modulus) < 0;
        }

        /// <summary>
        /// Whether the parts of a private key are the size of an honest key's, **before** any exponentiation: the modulus in bounds and odd, the public exponent small, the private exponent no larger than the
        /// modulus, the primes and the CRT exponents and coefficient no larger than half of it (and one byte), and p * q the modulus (the product of two numbers of half the size: no work to speak of). The
        /// review of the batch held the script thread for ten seconds with a 14500-bit part under a 4096-bit modulus; every part of an honest key passes (any form: PKCS#1, PKCS#8, any generator).
        /// </summary>
        internal static bool PrivateKeyParts(BigInteger n, BigInteger e, BigInteger d, BigInteger p, BigInteger q, BigInteger dp, BigInteger dq, BigInteger qinv)
        {
            int bits = n.BitLength;
            if (bits < MinKeyBits || bits > MaxKeyBits || !n.TestBit(0) || !PublicExponentAllowed(n, e))
                return false;
            if (d.SignValue <= 0 || p.SignValue <= 0 || q.SignValue <= 0 || dp.SignValue < 0 || dq.SignValue < 0 || qinv.SignValue <= 0)
                return false;
            int half = bits / 2 + 8;
            if (d.BitLength > bits || p.BitLength > half || q.BitLength > half || dp.BitLength > p.BitLength || dq.BitLength > q.BitLength || qinv.BitLength > p.BitLength)
                return false;
            return p.Multiply(q).Equals(n);
        }

        /// <summary>The structure of a private key whose parts are the size of an honest key's (see <see cref="PrivateKeyParts"/>), or null: **no library key object is made**, so nothing has been spent yet.</summary>
        private static RsaPrivateKeyStructure ReadPrivateKey(string pem, out bool tooLarge)
        {
            tooLarge = false;
            byte[] der = PemBody(pem, new[] { "RSA PRIVATE KEY", "PRIVATE KEY" }, out string label);
            if (der == null)
                return null;
            try
            {
                Asn1Sequence sequence;
                if (label == "RSA PRIVATE KEY")
                {
                    sequence = Asn1Sequence.GetInstance(der);
                }
                else
                {
                    PrivateKeyInfo info = PrivateKeyInfo.GetInstance(der);
                    if (!IsRsaKeyAlgorithm(info.PrivateKeyAlgorithm))
                        return null;
                    sequence = Asn1Sequence.GetInstance(info.ParsePrivateKey());
                }
                RsaPrivateKeyStructure k = RsaPrivateKeyStructure.GetInstance(sequence);
                if (k.Modulus.BitLength > MaxKeyBits)
                {
                    tooLarge = true;
                    return null;
                }
                if (!PrivateKeyParts(k.Modulus, k.PublicExponent, k.PrivateExponent, k.Prime1, k.Prime2, k.Exponent1, k.Exponent2, k.Coefficient))
                    return null;
                return k;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The structure of a public key of an allowed size and exponent, or null; no library key object is made.</summary>
        private static RsaPublicKeyStructure ReadPublicKey(string pem, out bool tooLarge)
        {
            tooLarge = false;
            byte[] der = PemBody(pem, new[] { "PUBLIC KEY", "RSA PUBLIC KEY" }, out string label);
            if (der == null)
                return null;
            try
            {
                Asn1Sequence sequence;
                if (label == "RSA PUBLIC KEY")
                {
                    sequence = Asn1Sequence.GetInstance(der);
                }
                else
                {
                    SubjectPublicKeyInfo info = SubjectPublicKeyInfo.GetInstance(der);
                    if (!IsRsaKeyAlgorithm(info.Algorithm))
                        return null;
                    sequence = Asn1Sequence.GetInstance(info.ParsePublicKey());
                }
                RsaPublicKeyStructure k = RsaPublicKeyStructure.GetInstance(sequence);
                if (k.Modulus.BitLength > MaxKeyBits)
                {
                    tooLarge = true;
                    return null;
                }
                if (k.Modulus.BitLength < MinKeyBits || !k.Modulus.TestBit(0) || !PublicExponentAllowed(k.Modulus, k.PublicExponent))
                    return null;
                return k;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// What one call is charged against the owner's and the region's thread time (<see cref="ScriptRegionLimits.TryTakeThreadTime"/>), in milliseconds of script thread, from the size of the modulus alone:
        /// measured, a call with a 4096-bit key takes 180 to 270 ms, **a verification as much as a signature** (the library checks a modulus when it makes the key, which costs about as much as the private
        /// operation: a public exponent of 65537 or of 64 bits makes no difference), and the work grows with the cube of the size (about an eighth for 2048 bits). At least a millisecond, so that a loop of
        /// anything is bounded.
        /// </summary>
        internal static double RsaCostMs(int modulusBits)
        {
            double size = modulusBits / 4096.0;
            return Math.Max(1.0, RsaFullKeyCostMs * size * size * size);
        }

        /// <summary>The cost charged for a call with a 4096-bit key: the slowest measured (docs/lsl-coverage.md, the security fixes of batch S1-2).</summary>
        internal const double RsaFullKeyCostMs = 270.0;

        /// <summary>
        /// The least a call that got as far as the library is charged, in milliseconds. A call is charged the **larger of the estimate (<see cref="RsaCostMs"/>) and the time it took**, so that the allowance is spent in
        /// real thread time: the library refuses a prime modulus only after its primality work (42 ms at 512 bits against an estimate of 1 ms); a key it refuses at once (an even modulus, a small factor) is charged
        /// the time it took, never less than this, so that no call is free.
        /// </summary>
        private const double RefusedKeyFloorMs = 0.1;

        private const string ValidAlgorithms = "sha1, sha224, sha256, sha384, sha512";

        /// <summary>
        /// How many times this script's calls have gone as far as making the library's key object (the check of a modulus that costs most of a call, about 130 ms at 4096 bits): a test's view of whether a
        /// refused call did any of that work, where the time the refusal took says as much about the machine. A call refused for the size of its key or for the allowance makes none.
        /// </summary>
        internal int RsaLibraryKeysMade { get; private set; }

        public string llSignRSA(string private_key, string msg, string algorithm)
        {
            IDigest digest = DigestFor(algorithm);
            if (digest == null)
            {
                ScriptShoutError("llSignRSA valid algorithms are: " + ValidAlgorithms);
                return string.Empty;
            }

            RsaPrivateKeyStructure parts = ReadPrivateKey(private_key, out bool tooLarge);
            if (parts == null)
            {
                ScriptShoutError(tooLarge ? "llSignRSA: the key is larger than " + MaxKeyBits + " bits" : "llSignRSA: failed to import key");
                return string.Empty;
            }
            // The allowance is taken from the size alone, before the library makes its key: that check of the modulus costs most of a call (about 130 ms at 4096 bits), so a call that is refused must not run it.
            double cost = RsaCostMs(parts.Modulus.BitLength);
            ScriptRegionLimits limits = ScriptRegionLimits.For(World);
            if (!limits.TryTakeThreadTime(m_host.OwnerID, cost, out ScriptRegionLimits.ThreadTimePayer payer))
            {
                ScriptShoutError("llSignRSA: too many calls, wait a moment");
                return string.Empty;
            }
            RsaPrivateCrtKeyParameters key;
            Stopwatch used = Stopwatch.StartNew();
            RsaLibraryKeysMade++;
            try
            {
                key = new RsaPrivateCrtKeyParameters(parts.Modulus, parts.PublicExponent, parts.PrivateExponent, parts.Prime1, parts.Prime2, parts.Exponent1, parts.Exponent2, parts.Coefficient);
            }
            catch (Exception)
            {
                limits.SettleThreadTime(m_host.OwnerID, cost, Math.Max(RefusedKeyFloorMs, limits.UsedMs(used)), payer);
                ScriptShoutError("llSignRSA: failed to import key");
                return string.Empty;
            }

            try
            {
                RsaDigestSigner signer = new RsaDigestSigner(digest);
                signer.Init(true, key);
                byte[] data = Encoding.UTF8.GetBytes(msg ?? string.Empty);
                signer.BlockUpdate(data, 0, data.Length);
                string signature = Convert.ToBase64String(signer.GenerateSignature());
                limits.SettleThreadTime(m_host.OwnerID, cost, Math.Max(cost, limits.UsedMs(used)), payer);
                return signature;
            }
            catch (Exception)
            {
                limits.SettleThreadTime(m_host.OwnerID, cost, Math.Max(RefusedKeyFloorMs, limits.UsedMs(used)), payer);
                ScriptShoutError("llSignRSA: failed to sign");   // a key too short for the digest, say: no detail of the key
                return string.Empty;
            }
        }

        public int llVerifyRSA(string public_key, string msg, string signature, string algorithm)
        {
            IDigest digest = DigestFor(algorithm);
            if (digest == null)
            {
                ScriptShoutError("llVerifyRSA valid algorithms are: " + ValidAlgorithms);
                return 0;
            }

            RsaPublicKeyStructure parts = ReadPublicKey(public_key, out bool tooLarge);
            if (parts == null)
            {
                ScriptShoutError(tooLarge ? "llVerifyRSA: the key is larger than " + MaxKeyBits + " bits" : "llVerifyRSA: failed to import public key");
                return 0;
            }

            try
            {
                if (string.IsNullOrEmpty(signature) || signature.Length > MaxSignatureChars)
                    return 0;
                // Standard base64; line breaks and spaces are ignored (forgiving input), and an unpadded signature is read as it is written.
                string text = Regex.Replace(signature, @"\s+", string.Empty);
                text = text.PadRight((text.Length + 3) / 4 * 4, '=');
                byte[] sig = Convert.FromBase64String(text);

                // Charged from the size alone before the library makes its key (see llSignRSA). A throttled verification answers 0 (not verified): Second Life's return value has no other way to say "not now".
                double cost = RsaCostMs(parts.Modulus.BitLength);
                ScriptRegionLimits limits = ScriptRegionLimits.For(World);
                if (!limits.TryTakeThreadTime(m_host.OwnerID, cost, out ScriptRegionLimits.ThreadTimePayer payer))
                {
                    ScriptShoutError("llVerifyRSA: too many calls, wait a moment");
                    return 0;
                }
                RsaKeyParameters key;
                Stopwatch used = Stopwatch.StartNew();
                RsaLibraryKeysMade++;
                try
                {
                    key = new RsaKeyParameters(false, parts.Modulus, parts.PublicExponent);
                }
                catch (Exception)
                {
                    limits.SettleThreadTime(m_host.OwnerID, cost, Math.Max(RefusedKeyFloorMs, limits.UsedMs(used)), payer);
                    ScriptShoutError("llVerifyRSA: failed to import public key");
                    return 0;
                }

                RsaDigestSigner verifier = new RsaDigestSigner(digest);
                verifier.Init(false, key);
                byte[] data = Encoding.UTF8.GetBytes(msg ?? string.Empty);
                verifier.BlockUpdate(data, 0, data.Length);
                bool verified = verifier.VerifySignature(sig);
                limits.SettleThreadTime(m_host.OwnerID, cost, Math.Max(cost, limits.UsedMs(used)), payer);
                return verified ? 1 : 0;
            }
            catch (Exception)
            {
                return 0;   // not base64, a signature of the wrong length, a key BouncyCastle refuses: not verified
            }
        }
    }
}
