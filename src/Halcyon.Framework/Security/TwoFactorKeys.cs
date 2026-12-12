using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.Security
{
    /// <summary>A code key sealed for storage: the ciphertext (with its 16-byte tag), the 12-byte nonce, and the id of the key that sealed it.</summary>
    public readonly record struct SealedSecret(byte[] Cipher, byte[] Nonce, string KeyId);

    /// <summary>
    /// The user server's secret key for two-factor login and what is derived from it (ADR 0051 decision 12.3, brief 123 item C5 stage 1). A code key (160 bits) is stored <b>sealed</b>: AES-256-GCM under the secret key with a
    /// random 12-byte nonce for each row and the account's id as the associated data, so that a row moved to another account does not open and a changed byte does not either. Two more keys are derived from the secret key with
    /// HKDF-SHA-256 and fixed labels: the key of the recovery codes' hashes and the key of the machine values' hashes, so that a database reader cannot test a guess at either. The secret key is 32 bytes, written as 64
    /// hexadecimal characters in a file only the user server is given. The key id is derived too (a short word that names which key sealed a row; it is not the key and gives nothing of it away), so that a key can be changed:
    /// the new key seals new rows, and the previous key (<see cref="TwoFactorKeys(byte[], byte[])"/>) still opens the old ones. A row that no key opens says so (<see cref="TryOpen"/> is false); it is never read as "no second factor".
    /// </summary>
    public sealed class TwoFactorKeys
    {
        /// <summary>The size of the secret key in bytes.</summary>
        public const int KeyBytes = 32;

        private const int NonceBytes = 12;
        private const int TagBytes = 16;

        private sealed class Ring
        {
            public byte[] Secret;
            public string Id;
            public byte[] RecoveryKey;
            public byte[] MachineKey;

            public static Ring From(byte[] secret)
            {
                Ring ring = new Ring { Secret = (byte[])secret.Clone() };
                ring.Id = Convert.ToHexStringLower(HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 4, null, Encoding.ASCII.GetBytes("halcyon two-factor key id")));
                ring.RecoveryKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, Encoding.ASCII.GetBytes("halcyon two-factor recovery codes"));
                ring.MachineKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, Encoding.ASCII.GetBytes("halcyon two-factor machine values"));
                return ring;
            }
        }

        private readonly Ring m_current;
        private readonly Ring m_previous;

        public TwoFactorKeys(byte[] current)
            : this(current, null)
        {
        }

        /// <param name="current">The key that seals new rows.</param>
        /// <param name="previous">The key being changed away from, or null: it still opens rows it sealed.</param>
        public TwoFactorKeys(byte[] current, byte[] previous)
        {
            if (current == null)
                throw new ArgumentNullException(nameof(current));
            if (current.Length != KeyBytes || (previous != null && previous.Length != KeyBytes))
                throw new ArgumentException("A two-factor secret key is " + KeyBytes + " bytes.");
            if (previous != null && CryptographicOperations.FixedTimeEquals(current, previous))
                throw new ArgumentException("The previous key is the current key.");

            m_current = Ring.From(current);
            m_previous = previous == null ? null : Ring.From(previous);
        }

        /// <summary>The id of the key that seals new rows.</summary>
        public string CurrentId
        {
            get { return m_current.Id; }
        }

        /// <summary>True when the id names the current key (a row under any other id is read with the previous key and should be sealed again).</summary>
        public bool IsCurrent(string keyId)
        {
            return String.Equals(keyId, m_current.Id, StringComparison.Ordinal);
        }

        /// <summary>True when a key this server holds (the current one, or the previous one while a key is being changed) is the one with this id. An empty id is a code made before the id was kept: it is not known to be lost.</summary>
        public bool Holds(string keyId)
        {
            if (String.IsNullOrEmpty(keyId))
                return true;
            return String.Equals(keyId, m_current.Id, StringComparison.Ordinal) || (m_previous != null && String.Equals(keyId, m_previous.Id, StringComparison.Ordinal));
        }

        /// <summary>The key of a file's text: exactly 64 hexadecimal characters, in either case, and nothing else (the caller trims the file's line ending).</summary>
        public static bool TryParseKey(string text, out byte[] key)
        {
            key = null;
            if (text == null || text.Length != KeyBytes * 2)
                return false;
            foreach (char c in text)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }

            key = Convert.FromHexString(text);
            return true;
        }

        /// <summary>Seals a code key for the account under the current key, with a fresh random nonce.</summary>
        public SealedSecret Seal(Guid user, byte[] secret)
        {
            if (secret == null)
                throw new ArgumentNullException(nameof(secret));

            byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            byte[] cipher = new byte[secret.Length];
            byte[] tag = new byte[TagBytes];
            using (AesGcm aes = new AesGcm(m_current.Secret, TagBytes))
                aes.Encrypt(nonce, secret, cipher, tag, Associated(user));

            byte[] stored = new byte[cipher.Length + TagBytes];
            Buffer.BlockCopy(cipher, 0, stored, 0, cipher.Length);
            Buffer.BlockCopy(tag, 0, stored, cipher.Length, TagBytes);
            return new SealedSecret(stored, nonce, m_current.Id);
        }

        /// <summary>Opens a sealed key. False, and no key, when no key of the ring has that id or the row does not open for this account (a wrong key, another account's row, a changed byte).</summary>
        public bool TryOpen(Guid user, byte[] cipher, byte[] nonce, string keyId, out byte[] secret)
        {
            secret = null;
            if (cipher == null || nonce == null || keyId == null || nonce.Length != NonceBytes || cipher.Length <= TagBytes)
                return false;

            Ring ring = String.Equals(keyId, m_current.Id, StringComparison.Ordinal) ? m_current
                : m_previous != null && String.Equals(keyId, m_previous.Id, StringComparison.Ordinal) ? m_previous : null;
            if (ring == null)
                return false;

            int length = cipher.Length - TagBytes;
            byte[] plain = new byte[length];
            try
            {
                using AesGcm aes = new AesGcm(ring.Secret, TagBytes);
                aes.Decrypt(nonce, cipher.AsSpan(0, length), cipher.AsSpan(length, TagBytes), plain, Associated(user));
            }
            catch (CryptographicException)
            {
                return false;
            }

            secret = plain;
            return true;
        }

        /// <summary>
        /// The keyed hashes of a recovery code (its 16 characters, upper case, no dashes) for the account, one for each key of the ring, the current key's first: a code made before a key was changed is still found
        /// under the previous key's hash. 64 lower-case hexadecimal characters each.
        /// </summary>
        public string[] RecoveryHashes(Guid user, string normalisedCode)
        {
            return Hashes(user, normalisedCode, r => r.RecoveryKey);
        }

        /// <summary>The keyed hashes of a viewer's machine value (<c>mac</c>) for the account, as <see cref="RecoveryHashes"/> under a label of their own.</summary>
        public string[] MachineHashes(Guid user, string machineValue)
        {
            return Hashes(user, machineValue, r => r.MachineKey);
        }

        private string[] Hashes(Guid user, string value, Func<Ring, byte[]> key)
        {
            List<string> hashes = new List<string> { Hash(key(m_current), user, value) };
            if (m_previous != null)
                hashes.Add(Hash(key(m_previous), user, value));
            return hashes.ToArray();
        }

        private static string Hash(byte[] key, Guid user, string value)
        {
            return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(user.ToString("D") + "\0" + (value ?? String.Empty))));
        }

        private static byte[] Associated(Guid user)
        {
            return Encoding.ASCII.GetBytes(user.ToString("D"));
        }
    }
}
