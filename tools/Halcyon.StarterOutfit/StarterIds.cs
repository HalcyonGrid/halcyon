using System;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.StarterOutfit
{
    /// <summary>Every identifier of the outfit is made from a name, so that a regeneration writes the same ones.</summary>
    public static class StarterIds
    {
        /// <summary>The namespace of every identifier the generator makes (RFC 4122 name-based UUIDs, version 5, SHA-1). A random version 4 UUID chosen once for this tool; it never changes.</summary>
        public const string Namespace = "7a3c1b52-2d0e-4f6a-9b1c-5e8d0a4f3c21";

        /// <summary>The name-based UUID (version 5) of <paramref name="name"/> in <paramref name="namespaceId"/>, in the text form with lower-case hex digits.</summary>
        public static string Version5(string namespaceId, string name)
        {
            // The namespace's 16 bytes in the order of its text (RFC 4122 section 4.3: network byte order), then the name's UTF-8 bytes.
            byte[] ns = Convert.FromHexString(namespaceId.Replace("-", "", StringComparison.Ordinal));
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            byte[] input = new byte[ns.Length + nameBytes.Length];
            Buffer.BlockCopy(ns, 0, input, 0, ns.Length);
            Buffer.BlockCopy(nameBytes, 0, input, ns.Length, nameBytes.Length);

            byte[] hash = SHA1.HashData(input);
            byte[] bytes = new byte[16];
            Buffer.BlockCopy(hash, 0, bytes, 0, 16);
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

            string hex = Convert.ToHexString(bytes).ToLowerInvariant();
            return hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20, 12);
        }

        /// <summary>
        /// The identifier of an asset of the outfit. It carries no revision: no release holds the outfit, so its content is changed in place and a grid that stored an earlier build of it is reset (AGENTS.md rule 16,
        /// docs/developing.md). Once a release holds the outfit, content that changes would need a new name here, since an asset store never replaces an asset.
        /// </summary>
        public static string Asset(string slot)
        {
            return Version5(Namespace, "asset:" + slot);
        }

        /// <summary>The identifier of a library item of the outfit. It does not depend on the revision.</summary>
        public static string Item(string slot)
        {
            return Version5(Namespace, "item:" + slot);
        }
    }
}
