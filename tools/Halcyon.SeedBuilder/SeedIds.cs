using System;
using System.Security.Cryptography;
using System.Text;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The identifiers of the seed world. The owner is the Compose test grid's <c>Test User</c> account, at the fixed UUID the user server's start-up command file gives it
    /// (<c>deploy/compose/config/userserver-startup-commands.txt</c>); every other identifier is made from a name, so that two builds of the same sources write the same ones.
    /// </summary>
    public static class SeedIds
    {
        /// <summary>The test account (<c>Test User</c>), owner and creator of everything in the world.</summary>
        public static readonly UUID TestAccount = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");

        /// <summary>A UUID made from <paramref name="name"/> alone (the first 16 bytes of its SHA-256, with the version and variant bits of an RFC 4122 name-based UUID).</summary>
        public static UUID Named(string name)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("halcyon-seed-world:" + name));
            byte[] bytes = new byte[16];
            Array.Copy(hash, bytes, 16);
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

            // LibreMetaverse's UUID reads its bytes in the order of the text form.
            return new UUID(bytes, 0);
        }

        /// <summary>A UUID made from a name and the bytes of a file, so that a changed script or notecard is a different asset.</summary>
        public static UUID ForContent(string name, byte[] content)
        {
            return Named(name + ":" + Convert.ToHexString(SHA256.HashData(content)));
        }
    }
}
