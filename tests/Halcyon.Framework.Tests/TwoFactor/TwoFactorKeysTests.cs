using System;
using System.Linq;
using System.Security.Cryptography;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// The key of two-factor login at rest (ADR 0051 decision 12.3, brief 123 item C5 stage 1): the 160-bit code key is sealed with AES-256-GCM under the user server's secret key, a random 12-byte nonce for each row and the
    /// account's id as the associated data; the two HMAC keys (recovery codes, machine values) are derived from the same secret with HKDF and fixed labels. A key that cannot open a row says so; it never says "no second factor".
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorKeysTests
    {
        private static readonly byte[] KeyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private static readonly byte[] KeyB = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
        private static readonly Guid Alice = Guid.Parse("6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c");
        private static readonly Guid Bob = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");

        private static byte[] Secret() => Totp.NewKey();

        [Test]
        public void ASecretSealedForAnAccountOpensForThatAccountUnderTheSameKey()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            byte[] secret = Secret();

            SealedSecret sealedSecret = keys.Seal(Alice, secret);

            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, sealedSecret.Nonce, sealedSecret.KeyId, out byte[] opened), Is.True);
            Assert.That(opened, Is.EqualTo(secret));
        }

        [Test]
        public void WhatIsStoredHoldsNeitherTheSecretNorItsText()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            byte[] secret = Secret();

            SealedSecret sealedSecret = keys.Seal(Alice, secret);

            Assert.That(sealedSecret.Cipher, Has.Length.EqualTo(secret.Length + 16), "the ciphertext and its 16-byte tag");
            Assert.That(Convert.ToHexString(sealedSecret.Cipher), Does.Not.Contain(Convert.ToHexString(secret)));
            Assert.That(Convert.ToHexString(sealedSecret.Cipher) + Convert.ToHexString(sealedSecret.Nonce) + sealedSecret.KeyId, Does.Not.Contain(Convert.ToHexString(KeyA)));
            Assert.That(Convert.ToHexString(sealedSecret.Cipher) + Convert.ToHexString(sealedSecret.Nonce) + sealedSecret.KeyId, Does.Not.Contain(Totp.Base32(secret)));
        }

        [Test]
        public void EachSealHasItsOwnRandomNonceOf12BytesSoTheSameSecretSealsDifferently()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            byte[] secret = Secret();

            SealedSecret one = keys.Seal(Alice, secret);
            SealedSecret two = keys.Seal(Alice, secret);

            Assert.That(one.Nonce, Has.Length.EqualTo(12));
            Assert.That(one.Nonce, Is.Not.EqualTo(two.Nonce));
            Assert.That(one.Cipher, Is.Not.EqualTo(two.Cipher));
        }

        [Test]
        public void ARowMovedToAnotherAccountDoesNotOpen()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            SealedSecret sealedSecret = keys.Seal(Alice, Secret());

            Assert.That(keys.TryOpen(Bob, sealedSecret.Cipher, sealedSecret.Nonce, sealedSecret.KeyId, out byte[] opened), Is.False);
            Assert.That(opened, Is.Null);
        }

        [Test]
        public void AnotherKeyFileDoesNotOpenARow()
        {
            SealedSecret sealedSecret = new TwoFactorKeys(KeyA).Seal(Alice, Secret());

            TwoFactorKeys wrong = new TwoFactorKeys(KeyB);

            Assert.That(wrong.TryOpen(Alice, sealedSecret.Cipher, sealedSecret.Nonce, sealedSecret.KeyId, out byte[] opened), Is.False);
            Assert.That(opened, Is.Null);
        }

        [Test]
        public void ARowWithAChangedByteOrNonceOrKeyIdDoesNotOpen()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            SealedSecret sealedSecret = keys.Seal(Alice, Secret());

            byte[] cipher = (byte[])sealedSecret.Cipher.Clone();
            cipher[3] ^= 1;
            byte[] nonce = (byte[])sealedSecret.Nonce.Clone();
            nonce[0] ^= 1;

            Assert.That(keys.TryOpen(Alice, cipher, sealedSecret.Nonce, sealedSecret.KeyId, out _), Is.False, "the ciphertext");
            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, nonce, sealedSecret.KeyId, out _), Is.False, "the nonce");
            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, sealedSecret.Nonce, "00000000", out _), Is.False, "a key id that is not either key's");
        }

        [Test]
        public void ARowOfTheWrongSizeOrNothingAtAllDoesNotOpenAndDoesNotThrow()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);
            SealedSecret sealedSecret = keys.Seal(Alice, Secret());

            Assert.That(keys.TryOpen(Alice, null, sealedSecret.Nonce, sealedSecret.KeyId, out _), Is.False);
            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, null, sealedSecret.KeyId, out _), Is.False);
            Assert.That(keys.TryOpen(Alice, Array.Empty<byte>(), sealedSecret.Nonce, sealedSecret.KeyId, out _), Is.False);
            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, new byte[5], sealedSecret.KeyId, out _), Is.False);
            Assert.That(keys.TryOpen(Alice, sealedSecret.Cipher, sealedSecret.Nonce, null, out _), Is.False);
        }

        [Test]
        public void TheKeyIdIsShortDerivedAndNotTheKey()
        {
            TwoFactorKeys a = new TwoFactorKeys(KeyA);
            TwoFactorKeys b = new TwoFactorKeys(KeyB);

            Assert.That(a.CurrentId, Has.Length.EqualTo(8).And.Matches("^[0-9a-f]{8}$"));
            Assert.That(a.CurrentId, Is.Not.EqualTo(b.CurrentId));
            Assert.That(a.CurrentId, Is.EqualTo(new TwoFactorKeys(KeyA).CurrentId), "the same key, the same id");
            Assert.That(Convert.ToHexString(KeyA).ToLowerInvariant(), Does.Not.Contain(a.CurrentId));
            Assert.That(a.Seal(Alice, Secret()).KeyId, Is.EqualTo(a.CurrentId));
        }

        [Test]
        public void ThePreviousKeyOpensARowTheOldKeySealedAndTheNewKeySealsNewRows()
        {
            SealedSecret old = new TwoFactorKeys(KeyA).Seal(Alice, Secret());
            TwoFactorKeys rotated = new TwoFactorKeys(KeyB, KeyA);

            Assert.That(rotated.TryOpen(Alice, old.Cipher, old.Nonce, old.KeyId, out byte[] opened), Is.True, "the key_id names the previous key");
            Assert.That(opened, Has.Length.EqualTo(20));
            Assert.That(rotated.Seal(Alice, Secret()).KeyId, Is.EqualTo(rotated.CurrentId));
            Assert.That(rotated.CurrentId, Is.Not.EqualTo(old.KeyId));
            Assert.That(rotated.IsCurrent(old.KeyId), Is.False);
            Assert.That(rotated.IsCurrent(rotated.CurrentId), Is.True);
        }

        [Test]
        public void WithNoPreviousKeyARowOfAnOldKeyDoesNotOpen()
        {
            SealedSecret old = new TwoFactorKeys(KeyA).Seal(Alice, Secret());

            Assert.That(new TwoFactorKeys(KeyB).TryOpen(Alice, old.Cipher, old.Nonce, old.KeyId, out _), Is.False);
        }

        [Test]
        public void TheSameKeyAsCurrentAndPreviousIsRefused()
        {
            Assert.Throws<ArgumentException>(() => new TwoFactorKeys(KeyA, KeyA));
        }

        [Test]
        public void AKeyThatIsNot32BytesIsRefused()
        {
            Assert.Throws<ArgumentException>(() => new TwoFactorKeys(new byte[31]));
            Assert.Throws<ArgumentException>(() => new TwoFactorKeys(KeyA, new byte[33]));
            Assert.Throws<ArgumentNullException>(() => new TwoFactorKeys(null));
        }

        // The file's text: 64 hexadecimal characters.

        [Test]
        public void SixtyFourHexCharactersAreAKeyInEitherCase()
        {
            string hex = Convert.ToHexString(KeyA);

            Assert.That(TwoFactorKeys.TryParseKey(hex, out byte[] key), Is.True);
            Assert.That(key, Is.EqualTo(KeyA));
            Assert.That(TwoFactorKeys.TryParseKey(hex.ToLowerInvariant(), out key), Is.True);
            Assert.That(key, Is.EqualTo(KeyA));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("0123")]
        [TestCase("00112233445566778899aabbccddeeff00112233445566778899aabbccddeef")]
        [TestCase("00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff0")]
        [TestCase("00112233445566778899aabbccddeeff00112233445566778899aabbccddeefg")]
        [TestCase(" 00112233445566778899aabbccddeeff00112233445566778899aabbccddeef")]
        public void AnythingElseIsNotAKey(string text)
        {
            Assert.That(TwoFactorKeys.TryParseKey(text, out byte[] key), Is.False);
            Assert.That(key, Is.Null);
        }

        // The two derived HMAC keys.

        [Test]
        public void ARecoveryCodesHashIsKeyedPerAccountAndHoldsNothingOfTheCode()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);

            string hash = keys.RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single();

            Assert.That(hash, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
            Assert.That(hash, Is.EqualTo(keys.RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single()));
            Assert.That(hash, Is.Not.EqualTo(keys.RecoveryHashes(Bob, "ABCDEFGHIJKLMNOP").Single()), "another account");
            Assert.That(hash, Is.Not.EqualTo(new TwoFactorKeys(KeyB).RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single()), "another key");
            Assert.That(hash, Is.Not.EqualTo(Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("ABCDEFGHIJKLMNOP")))), "keyed, not a bare hash of the code");
        }

        [Test]
        public void ARecoveryCodeIsHashedUnderThePreviousKeyToo()
        {
            TwoFactorKeys rotated = new TwoFactorKeys(KeyB, KeyA);

            string[] hashes = rotated.RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP");

            Assert.That(hashes, Has.Length.EqualTo(2));
            Assert.That(hashes[0], Is.EqualTo(new TwoFactorKeys(KeyB).RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single()), "the current key first");
            Assert.That(hashes[1], Is.EqualTo(new TwoFactorKeys(KeyA).RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single()), "then the previous one: a code made before the change still counts");
        }

        [Test]
        public void ARecoveryHashAndAMachineHashAreUnderDifferentLabelsSoOneNeverStandsForTheOther()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);

            Assert.That(keys.MachineHashes(Alice, "ABCDEFGHIJKLMNOP").Single(), Is.Not.EqualTo(keys.RecoveryHashes(Alice, "ABCDEFGHIJKLMNOP").Single()));
        }

        [Test]
        public void AMachineHashIsKeyedAndPerAccount()
        {
            TwoFactorKeys keys = new TwoFactorKeys(KeyA);

            string hash = keys.MachineHashes(Alice, "00:11:22:33:44:55").Single();

            Assert.That(hash, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
            Assert.That(hash, Is.Not.EqualTo(keys.MachineHashes(Bob, "00:11:22:33:44:55").Single()));
            Assert.That(hash, Is.Not.EqualTo(keys.MachineHashes(Alice, "00:11:22:33:44:56").Single()));
            Assert.That(hash, Is.Not.EqualTo(new TwoFactorKeys(KeyB).MachineHashes(Alice, "00:11:22:33:44:55").Single()));
        }
    }
}
