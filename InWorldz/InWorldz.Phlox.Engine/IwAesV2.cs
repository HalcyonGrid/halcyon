using System;
using System.Security.Cryptography;
using System.Text;

namespace InWorldz.Phlox.Engine
{
    /// <summary>
    /// The version 2 ciphertext of iwStringCodec "aes" (ADR scripting/0002), as bytes: N || C || T.
    /// N is 24 random bytes. HKDF-SHA256 with the script's key as input keying material, N as salt and
    /// the ASCII info string below turns them into 44 bytes: a 32-byte message key and a 12-byte nonce.
    /// C and T are AES-256-GCM of the plaintext under those, with the UTF-8 "context" as associated data
    /// and a 16-byte tag. Only System.Security.Cryptography is used. Text, codecs and the "HAL2:" prefix
    /// are the caller's business (LSLSystemAPI.iwStringCodec); this class never throws on bad ciphertext.
    /// </summary>
    internal static class IwAesV2
    {
        internal const int NonceLength = 24;
        internal const int TagLength = 16;
        private const int KeyLength = 32;
        private const int GcmNonceLength = 12;

        private static readonly byte[] Info = Encoding.ASCII.GetBytes("Halcyon iwStringCodec aes v2");

        /// <summary>False when the platform's crypto library has no AES-GCM.</summary>
        internal static bool IsSupported => AesGcm.IsSupported;

        /// <summary>The key lengths AES takes, in bytes.</summary>
        internal static bool IsValidKeyLength(int length) => length == 16 || length == 24 || length == 32;

        /// <summary>Encrypts with a fresh random N.</summary>
        internal static byte[] Encrypt(byte[] plaintext, byte[] key, byte[] context)
        {
            return Encrypt(plaintext, key, context, RandomNumberGenerator.GetBytes(NonceLength));
        }

        /// <summary>
        /// Encrypts with the given N. The only place N enters, so that a test can fix it for a known answer; nothing
        /// outside the tests gives a nonce.
        /// </summary>
        internal static byte[] Encrypt(byte[] plaintext, byte[] key, byte[] context, byte[] nonce)
        {
            if (nonce.Length != NonceLength)
                throw new ArgumentException("The nonce is " + NonceLength + " bytes.", nameof(nonce));

            Span<byte> okm = stackalloc byte[KeyLength + GcmNonceLength];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key, okm, nonce, Info);

            byte[] output = new byte[NonceLength + plaintext.Length + TagLength];
            nonce.CopyTo(output, 0);
            try
            {
                using (var gcm = new AesGcm(okm.Slice(0, KeyLength), TagLength))
                {
                    gcm.Encrypt(
                        okm.Slice(KeyLength, GcmNonceLength),
                        plaintext,
                        output.AsSpan(NonceLength, plaintext.Length),
                        output.AsSpan(NonceLength + plaintext.Length, TagLength),
                        context);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(okm);
            }
            return output;
        }

        /// <summary>
        /// Opens N || C || T. False, with no plaintext, for anything that is not exactly what Encrypt made under this key and
        /// context: too short, any bit changed, another key or context.
        /// </summary>
        internal static bool TryDecrypt(byte[] sealedBytes, byte[] key, byte[] context, out byte[] plaintext)
        {
            plaintext = null;
            if (sealedBytes == null || sealedBytes.Length < NonceLength + TagLength)
                return false;

            int length = sealedBytes.Length - NonceLength - TagLength;
            Span<byte> okm = stackalloc byte[KeyLength + GcmNonceLength];
            try
            {
                HKDF.DeriveKey(HashAlgorithmName.SHA256, key, okm, sealedBytes.AsSpan(0, NonceLength), Info);
                byte[] result = new byte[length];
                using (var gcm = new AesGcm(okm.Slice(0, KeyLength), TagLength))
                {
                    gcm.Decrypt(
                        okm.Slice(KeyLength, GcmNonceLength),
                        sealedBytes.AsSpan(NonceLength, length),
                        sealedBytes.AsSpan(NonceLength + length, TagLength),
                        result,
                        context);
                }
                plaintext = result;
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(okm);
            }
        }
    }
}
