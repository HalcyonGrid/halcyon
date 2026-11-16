using System;
using System.Security.Cryptography;

namespace InWorldz.Phlox.Engine
{
    /// <summary>
    /// The old iwStringCodec "aes" format (ADR scripting/0002): plain AES-CBC with PKCS7 padding under the script's key
    /// and a caller-chosen IV, no authentication, which is why it is insecure: a ciphertext can be changed without the
    /// decryptor noticing, and a script that acts differently on "" and on text is a padding oracle. Kept so that data
    /// stored by earlier versions can be read (decryption, when the call passes its "vector") and for outside software that
    /// still decrypts CBC ("mode", "cbc", encryption). Byte for byte what the released versions wrote and read.
    /// </summary>
    internal static class IwAesCbc
    {
        internal static byte[] Encrypt(byte[] plaintext, byte[] key, byte[] iv)
        {
            using (Aes aes = Aes.Create())
            {
                aes.Key = key;
                return aes.EncryptCbc(plaintext, iv, PaddingMode.PKCS7);
            }
        }

        /// <summary>
        /// Decrypts the whole buffer and checks the padding (the .NET 11 build of the old code read one CryptoStream.Read, which
        /// held back the last block and never looked at the padding). False for anything that is not a whole number of
        /// blocks, or whose padding is wrong.
        /// </summary>
        internal static bool TryDecrypt(byte[] ciphertext, byte[] key, byte[] iv, out byte[] plaintext)
        {
            plaintext = null;
            if (ciphertext == null || ciphertext.Length == 0 || ciphertext.Length % 16 != 0)
                return false;
            try
            {
                using (Aes aes = Aes.Create())
                {
                    aes.Key = key;
                    plaintext = aes.DecryptCbc(ciphertext, iv, PaddingMode.PKCS7);
                    return true;
                }
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }
}
