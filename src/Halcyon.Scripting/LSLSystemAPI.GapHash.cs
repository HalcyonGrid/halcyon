// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Security.Cryptography;
using System.Text;
using LibreMetaverse;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The digest and colour functions of the LSL gap check (docs/lsl-coverage.md): <c>llComputeHash</c>, <c>llHMAC</c>, <c>llSHA256String</c>, <c>llsRGB2Linear</c> and <c>llLinear2sRGB</c>.
    /// <para>
    /// A string is hashed as its UTF-8 bytes. MD5 and SHA-1 are here because Second Life's functions offer them, not as advice: a script that wants a digest to mean something takes SHA-256 or better.
    /// An algorithm name that is not one of the supported ones is an empty result and a fixed phrase on the debug channel that never echoes the name. Nothing here keeps a key or a message past the call.
    /// </para>
    /// </summary>
    public partial class LSLSystemAPI
    {
        public string llComputeHash(string message, string algorithm)
        {
            byte[] data = Encoding.UTF8.GetBytes(message ?? string.Empty);
            string name = algorithm ?? string.Empty;
            byte[] digest;
            if (string.Equals(name, "md5_sha1", StringComparison.OrdinalIgnoreCase))
            {
                byte[] md5 = LslDigests.Compute("md5", data);
                byte[] sha1 = LslDigests.Compute("sha1", data);
                return (Convert.ToHexString(md5) + Convert.ToHexString(sha1)).ToLowerInvariant();
            }
            digest = LslDigests.Compute(name, data);
            if (digest == null)
            {
                ScriptShoutError("llComputeHash: unsupported algorithm");
                return string.Empty;
            }
            return Convert.ToHexString(digest).ToLowerInvariant();
        }

        public string llHMAC(string private_key, string msg, string algorithm)
        {
            byte[] mac = LslDigests.Hmac(algorithm ?? string.Empty, Encoding.UTF8.GetBytes(private_key ?? string.Empty), Encoding.UTF8.GetBytes(msg ?? string.Empty));
            if (mac == null)
            {
                ScriptShoutError("llHMAC: unsupported algorithm");
                return string.Empty;
            }
            return Convert.ToBase64String(mac);
        }

        public string llSHA256String(string src)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(src ?? string.Empty))).ToLowerInvariant();
        }

        public LSL_Vector llsRGB2Linear(LSL_Vector srgb)
        {
            return new LSL_Vector(SrgbToLinear(srgb.X), SrgbToLinear(srgb.Y), SrgbToLinear(srgb.Z));
        }

        public LSL_Vector llLinear2sRGB(LSL_Vector color)
        {
            return new LSL_Vector(LinearToSrgb(color.X), LinearToSrgb(color.Y), LinearToSrgb(color.Z));
        }

        // The piecewise curve of IEC 61966-2-1, applied as it stands (no clamping): below the knee the linear segment, which also covers a negative component.
        private static float SrgbToLinear(float c)
        {
            return c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static float LinearToSrgb(float c)
        {
            return c <= 0.0031308f ? c * 12.92f : (float)(1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055);
        }
    }

    /// <summary>The digests <c>llComputeHash</c> and <c>llHMAC</c> offer. SHA-224 is not in .NET, so it is here: SHA-256's compression function with SHA-224's initial values, cut to 28 bytes.</summary>
    internal static class LslDigests
    {
        /// <summary>The digest of <paramref name="data"/> by a name (md5, sha1, sha224, sha256, sha384 or sha512, in any case), or null for any other name.</summary>
        public static byte[] Compute(string algorithm, byte[] data)
        {
            if (string.Equals(algorithm, "md5", StringComparison.OrdinalIgnoreCase))
                return MD5.HashData(data);
            if (string.Equals(algorithm, "sha1", StringComparison.OrdinalIgnoreCase))
                return SHA1.HashData(data);
            if (string.Equals(algorithm, "sha224", StringComparison.OrdinalIgnoreCase))
                return Sha224(data);
            if (string.Equals(algorithm, "sha256", StringComparison.OrdinalIgnoreCase))
                return SHA256.HashData(data);
            if (string.Equals(algorithm, "sha384", StringComparison.OrdinalIgnoreCase))
                return SHA384.HashData(data);
            if (string.Equals(algorithm, "sha512", StringComparison.OrdinalIgnoreCase))
                return SHA512.HashData(data);
            return null;
        }

        private static int BlockSize(string algorithm)
        {
            return string.Equals(algorithm, "sha384", StringComparison.OrdinalIgnoreCase) || string.Equals(algorithm, "sha512", StringComparison.OrdinalIgnoreCase) ? 128 : 64;
        }

        /// <summary>HMAC (RFC 2104) over any of the digests above except none: null when the name is not one (the same names as <see cref="Compute"/>).</summary>
        public static byte[] Hmac(string algorithm, byte[] key, byte[] message)
        {
            if (Compute(algorithm, Array.Empty<byte>()) == null)
                return null;

            int block = BlockSize(algorithm);
            byte[] k = key.Length > block ? Compute(algorithm, key) : key;
            byte[] inner = new byte[block + message.Length];
            byte[] outer = new byte[block + Compute(algorithm, Array.Empty<byte>()).Length];
            for (int i = 0; i < block; i++)
            {
                byte b = i < k.Length ? k[i] : (byte)0;
                inner[i] = (byte)(b ^ 0x36);
                outer[i] = (byte)(b ^ 0x5c);
            }
            Array.Copy(message, 0, inner, block, message.Length);
            byte[] innerDigest = Compute(algorithm, inner);
            Array.Copy(innerDigest, 0, outer, block, innerDigest.Length);
            return Compute(algorithm, outer);
        }

        private static readonly uint[] K =
        {
            0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
            0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
            0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
            0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
        };

        private static uint Rotr(uint x, int n)
        {
            return (x >> n) | (x << (32 - n));
        }

        private static byte[] Sha224(byte[] data)
        {
            uint[] h = { 0xc1059ed8, 0x367cd507, 0x3070dd17, 0xf70e5939, 0xffc00b31, 0x68581511, 0x64f98fa7, 0xbefa4fa4 };

            // Padding: a one bit, zeros, and the length in bits as 64 bits.
            long total = ((data.LongLength + 8) / 64 + 1) * 64;
            byte[] padded = new byte[total];
            Array.Copy(data, padded, data.Length);
            padded[data.Length] = 0x80;
            ulong bits = (ulong)data.LongLength * 8;
            for (int i = 0; i < 8; i++)
                padded[total - 1 - i] = (byte)(bits >> (8 * i));

            uint[] w = new uint[64];
            for (long chunk = 0; chunk < total; chunk += 64)
            {
                for (int i = 0; i < 16; i++)
                    w[i] = (uint)(padded[chunk + 4 * i] << 24 | padded[chunk + 4 * i + 1] << 16 | padded[chunk + 4 * i + 2] << 8 | padded[chunk + 4 * i + 3]);
                for (int i = 16; i < 64; i++)
                {
                    uint s0 = Rotr(w[i - 15], 7) ^ Rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
                    uint s1 = Rotr(w[i - 2], 17) ^ Rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
                    w[i] = w[i - 16] + s0 + w[i - 7] + s1;
                }

                uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
                for (int i = 0; i < 64; i++)
                {
                    uint t1 = hh + (Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25)) + ((e & f) ^ (~e & g)) + K[i] + w[i];
                    uint t2 = (Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
                    hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
                }
                h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
            }

            byte[] digest = new byte[28];
            for (int i = 0; i < 7; i++)
            {
                digest[4 * i] = (byte)(h[i] >> 24);
                digest[4 * i + 1] = (byte)(h[i] >> 16);
                digest[4 * i + 2] = (byte)(h[i] >> 8);
                digest[4 * i + 3] = (byte)h[i];
            }
            return digest;
        }
    }
}
