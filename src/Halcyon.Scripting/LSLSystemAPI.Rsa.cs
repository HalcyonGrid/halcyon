// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Halcyon.Scripting
{
    /// <summary>
    /// <c>llSignRSA</c> and <c>llVerifyRSA</c> of handoff brief 105 batch S1-2 (docs/lsl-coverage.md): RSA signatures (PKCS#1 version 1.5, with the digest named) over the UTF-8 bytes of the
    /// message, from a PEM key the script holds, through BouncyCastle (<c>BouncyCastle.Cryptography</c>, the one the grid's password hashing already uses: released 2026-07-30 and actively maintained,
    /// the .NET RSA class has no SHA-224). The key is bounded (<see cref="MaxKeyBits"/>), the PEM text is bounded, nothing is logged, and a failure is a fixed message and an empty result.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The largest RSA modulus either function takes (bits) and the smallest. A key outside them is refused before any arithmetic: a 16384-bit private operation would hold a script thread for seconds.</summary>
        internal const int MaxKeyBits = 4096;
        internal const int MinKeyBits = 512;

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

        private static RsaKeyParameters ReadPrivateKey(string pem)
        {
            byte[] der = PemBody(pem, new[] { "RSA PRIVATE KEY", "PRIVATE KEY" }, out string label);
            if (der == null)
                return null;
            try
            {
                if (label == "RSA PRIVATE KEY")
                {
                    RsaPrivateKeyStructure k = RsaPrivateKeyStructure.GetInstance(Asn1Sequence.GetInstance(der));
                    return new RsaPrivateCrtKeyParameters(k.Modulus, k.PublicExponent, k.PrivateExponent, k.Prime1, k.Prime2, k.Exponent1, k.Exponent2, k.Coefficient);
                }
                return PrivateKeyFactory.CreateKey(der) as RsaKeyParameters;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static RsaKeyParameters ReadPublicKey(string pem)
        {
            byte[] der = PemBody(pem, new[] { "PUBLIC KEY", "RSA PUBLIC KEY" }, out string label);
            if (der == null)
                return null;
            try
            {
                if (label == "RSA PUBLIC KEY")
                {
                    RsaPublicKeyStructure k = RsaPublicKeyStructure.GetInstance(Asn1Sequence.GetInstance(der));
                    return new RsaKeyParameters(false, k.Modulus, k.PublicExponent);
                }
                return PublicKeyFactory.CreateKey(der) as RsaKeyParameters;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool KeySizeAllowed(RsaKeyParameters key)
        {
            int bits = key.Modulus.BitLength;
            return bits >= MinKeyBits && bits <= MaxKeyBits;
        }

        private const string ValidAlgorithms = "sha1, sha224, sha256, sha384, sha512";

        public string llSignRSA(string private_key, string msg, string algorithm)
        {
            IDigest digest = DigestFor(algorithm);
            if (digest == null)
            {
                ScriptShoutError("llSignRSA valid algorithms are: " + ValidAlgorithms);
                return string.Empty;
            }

            RsaKeyParameters key = ReadPrivateKey(private_key);
            if (key == null || !key.IsPrivate || !KeySizeAllowed(key))
            {
                ScriptShoutError(key != null && key.IsPrivate && key.Modulus.BitLength > MaxKeyBits ? "llSignRSA: the key is larger than " + MaxKeyBits + " bits" : "llSignRSA: failed to import key");
                return string.Empty;
            }

            try
            {
                RsaDigestSigner signer = new RsaDigestSigner(digest);
                signer.Init(true, key);
                byte[] data = Encoding.UTF8.GetBytes(msg ?? string.Empty);
                signer.BlockUpdate(data, 0, data.Length);
                return Convert.ToBase64String(signer.GenerateSignature());
            }
            catch (Exception)
            {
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

            RsaKeyParameters key = ReadPublicKey(public_key);
            if (key == null || key.IsPrivate || !KeySizeAllowed(key))
            {
                ScriptShoutError(key != null && !key.IsPrivate && key.Modulus.BitLength > MaxKeyBits ? "llVerifyRSA: the key is larger than " + MaxKeyBits + " bits" : "llVerifyRSA: failed to import public key");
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

                RsaDigestSigner verifier = new RsaDigestSigner(digest);
                verifier.Init(false, key);
                byte[] data = Encoding.UTF8.GetBytes(msg ?? string.Empty);
                verifier.BlockUpdate(data, 0, data.Length);
                return verifier.VerifySignature(sig) ? 1 : 0;
            }
            catch (Exception)
            {
                return 0;   // not base64, a signature of the wrong length, a key BouncyCastle refuses: not verified
            }
        }
    }
}
