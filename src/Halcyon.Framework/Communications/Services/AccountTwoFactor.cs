using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Data.MySQL;
using Halcyon.Security;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>Whether an account has a second factor: none, begun but not yet proved with a code (it asks nothing at login), or on.</summary>
    public enum TwoFactorState
    {
        None,
        Pending,
        On,
    }

    public enum BeginOutcome
    {
        Begun,

        /// <summary>The second factor is on already: it is turned off before a new key is made.</summary>
        AlreadyOn,
    }

    public enum ConfirmOutcome
    {
        Confirmed,
        NotPending,
        Wrong,
        Locked,
        AddressRefused,
        Unreadable,
        Unavailable,
    }

    public enum CodeOutcome
    {
        /// <summary>A code of the clock, accepted once.</summary>
        Accepted,

        /// <summary>A recovery code, used up.</summary>
        AcceptedRecovery,

        Wrong,

        /// <summary>The account's second factor is locked (ten wrong codes in an hour): a right code is refused too.</summary>
        Locked,

        /// <summary>This address has had too many wrong codes for this account in a quarter of an hour.</summary>
        AddressRefused,

        /// <summary>The account has no second factor (or has begun one and not proved it): nothing is asked.</summary>
        NotOn,

        /// <summary>The row exists but the key file cannot read it. Never "no second factor": the login is refused.</summary>
        Unreadable,

        /// <summary>The counters cannot be read, so the answer cannot be limited: refused, and no step is spent.</summary>
        Unavailable,
    }

    /// <param name="Outcome">The answer.</param>
    /// <param name="RetryAfter">For <see cref="CodeOutcome.Locked"/> and <see cref="CodeOutcome.AddressRefused"/>: when to try again.</param>
    public readonly record struct CodeCheck(CodeOutcome Outcome, TimeSpan RetryAfter = default);

    /// <param name="State">Whether it is none, pending or on.</param>
    /// <param name="RecoveryCodesLeft">Recovery codes not yet used.</param>
    /// <param name="Computers">Remembered computers that have not lapsed.</param>
    /// <param name="LockedUntil">Seconds since the epoch the lock ends, or 0 when the second factor is not locked now.</param>
    /// <param name="Confirmed">Seconds since the epoch it was turned on, or 0.</param>
    /// <param name="RecoveryCodesLost">Recovery codes not yet used that no key this server holds can check any more (made under a key that was changed away from and removed): they are not counted in <paramref name="RecoveryCodesLeft"/>.</param>
    public sealed record TwoFactorStatus(TwoFactorState State, int RecoveryCodesLeft, int Computers, long LockedUntil, long Confirmed, int RecoveryCodesLost = 0);

    /// <summary>
    /// What the user server knows of an account's second factor (ADR 0051 decision 12, brief 123 item C5 stage 1): turning it on (<see cref="Begin"/> makes and seals the key and shows it once; <see cref="Confirm"/> proves
    /// it with a code and shows the ten recovery codes once), the check of a code or a recovery code (<see cref="Verify"/>), turning it off, new recovery codes, and the computers a resident asked it to remember.
    /// <para>
    /// <b>Verify is where the limits live</b>, so that no caller (the login of stage 2, the account page, the password change) can ask for codes without them: five wrong codes from an address for an account in a quarter of
    /// an hour and that address is refused; ten wrong in an hour from anywhere and the account's second factor is locked for a quarter of an hour, doubling with each lock up to a day. The counters are the shared
    /// <see cref="IThrottleCounters"/>, and the lock is in the database row, so that neither a restart of the counters nor another copy of the user server forgets it. A counter that cannot be read refuses the check (the
    /// answer cannot be limited) and spends no step. A database that fails throws: it is never read as "no second factor".
    /// </para>
    /// <para>A code is accepted once: its step must be above the row's last step, and raising the last step is one conditional statement, so that two checks at once of one code have one winner. Nothing here logs a code, a key, a hash or an id.</para>
    /// </summary>
    public sealed class AccountTwoFactor
    {
        /// <summary>Recovery codes made at a time.</summary>
        public const int RecoveryCodeCount = 10;

        private static readonly TimeSpan PairWindow = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan AccountWindow = TimeSpan.FromHours(1);
        private const int PairLimit = 5;
        private const int AccountLimit = 10;
        private static readonly TimeSpan AccountDayWindow = TimeSpan.FromHours(24);
        private const int AccountDayLimit = 10;
        private const int LockBaseSeconds = 15 * 60;
        private const int LockMaxSeconds = 24 * 60 * 60;

        /// <summary>The lock level falls one step for each whole day since the last lock ended (M2 of the C5 review): an attack that goes on climbs to a day, an hour of guessing does not keep a resident out for good.</summary>
        private const int LockDecaySeconds = 24 * 60 * 60;

        private readonly AccountTwoFactorStore m_store;
        private readonly TwoFactorKeys m_keys;
        private readonly IThrottleCounters m_counters;
        private readonly int m_rememberDays;
        private readonly TimeProvider m_clock;

        public AccountTwoFactor(AccountTwoFactorStore store, TwoFactorKeys keys, IThrottleCounters counters, int rememberDays, TimeProvider clock)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_keys = keys ?? throw new ArgumentNullException(nameof(keys));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            m_rememberDays = Math.Max(0, rememberDays);
            m_clock = clock ?? TimeProvider.System;
        }

        /// <summary>The days a remembered computer is remembered (0: none is).</summary>
        public int RememberDays => m_rememberDays;

        // ---- state ----

        /// <summary>The account's second factor as the account page shows it. A confirmed row is "on" whatever the key file can read: the state is a column, never a decryption.</summary>
        public TwoFactorStatus Status(Guid user)
        {
            TwoFactorRow row = m_store.Get(user);
            if (row == null)
                return new TwoFactorStatus(TwoFactorState.None, 0, 0, 0, 0);
            if (row.Confirmed == 0)
                return new TwoFactorStatus(TwoFactorState.Pending, 0, 0, 0, 0);

            int left = 0;
            int lost = 0;
            foreach (KeyValuePair<string, int> group in m_store.UnusedRecoveryCodesByKey(user))
            {
                if (m_keys.Holds(group.Key))
                    left += group.Value;
                else
                    lost += group.Value;
            }

            return new TwoFactorStatus(TwoFactorState.On, left, m_store.Computers(user).Count, row.LockedUntil > row.Now ? row.LockedUntil : 0, row.Confirmed, lost);
        }

        /// <summary>True when the account's second factor is confirmed. One read; the state is a column, so a key the key file cannot read is still on.</summary>
        public bool IsOn(Guid user)
        {
            TwoFactorRow row = m_store.Get(user);
            return row != null && row.Confirmed != 0;
        }

        // ---- turning on ----

        /// <summary>
        /// Makes a new key, seals it into an unconfirmed row (replacing an earlier unconfirmed one) and returns it as base32 for the resident to put into an authenticator: the only time it is shown. An account that has the
        /// second factor on is not given another key: <see cref="BeginOutcome.AlreadyOn"/>, <paramref name="secretBase32"/> null.
        /// </summary>
        public BeginOutcome Begin(Guid user, out string secretBase32)
        {
            secretBase32 = null;
            byte[] key = Totp.NewKey();
            SealedSecret sealedKey = m_keys.Seal(user, key);
            if (!m_store.Begin(user, sealedKey.Cipher, sealedKey.Nonce, sealedKey.KeyId))
                return BeginOutcome.AlreadyOn;

            secretBase32 = Totp.Base32(key);
            CryptographicOperations.ZeroMemory(key);
            return BeginOutcome.Begun;
        }

        /// <summary>
        /// Proves the begun key with a code of it and turns the second factor on, returning the ten recovery codes (the only time they are shown). The same limits as a login code apply. The code that proved it is spent.
        /// </summary>
        public ConfirmOutcome Confirm(Guid user, string code, IPAddress address, out string[] recoveryCodes)
        {
            recoveryCodes = null;
            TwoFactorRow row = m_store.Get(user);
            if (row == null || row.Confirmed != 0)
                return ConfirmOutcome.NotPending;

            CodeCheck gate = Gate(user, row, address, out string pair);
            if (gate.Outcome == CodeOutcome.Locked)
                return ConfirmOutcome.Locked;
            if (gate.Outcome == CodeOutcome.AddressRefused)
                return ConfirmOutcome.AddressRefused;
            if (gate.Outcome == CodeOutcome.Unavailable)
                return ConfirmOutcome.Unavailable;

            if (!m_keys.TryOpen(user, row.Cipher, row.Nonce, row.KeyId, out byte[] secret))
                return ConfirmOutcome.Unreadable;

            try
            {
                string normalised = Normalise(code);
                if (normalised == null || !IsCode(normalised) || !Totp.TryMatch(secret, normalised, m_clock.GetUtcNow().ToUnixTimeSeconds(), 0, out long step))
                {
                    Wrong(user);
                    return ConfirmOutcome.Wrong;
                }

                string[] shown = NewCodes(user, out string[] hashes);
                if (!m_store.Confirm(user, row.Nonce, step, hashes, m_keys.CurrentId))
                    return ConfirmOutcome.NotPending;

                Right(user, pair, row);
                recoveryCodes = shown;
                return ConfirmOutcome.Confirmed;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        // ---- the check of a code ----

        /// <summary>
        /// Checks what a resident typed for the account: a six digit code of the clock (spaces and dashes ignored; the step before, the current and the next are accepted, a step once) or a recovery code (upper or lower
        /// case, dashes optional; used up). See the class summary for the limits.
        /// </summary>
        public CodeCheck Verify(Guid user, string input, IPAddress address)
        {
            TwoFactorRow row = m_store.Get(user);
            if (row == null || row.Confirmed == 0)
                return new CodeCheck(CodeOutcome.NotOn);

            // A recovery code is 80 bits of randomness, not guessable: it is accepted while the second factor is locked and from an address that has spent its tries, so a password holder cannot keep a resident out who holds a
            // printout (M2 of the C5 review). A wrong one is still counted, as a wrong code is, so it feeds the limits that protect the 20-bit code space. Only a code of the clock goes through the lock and the address limit.
            string normalised = Normalise(input);
            bool recovery = normalised != null && !IsCode(normalised) && IsRecoveryCode(normalised);
            string pair;
            if (recovery)
            {
                pair = PairKey(user, address);
            }
            else
            {
                CodeCheck gate = Gate(user, row, address, out pair);
                if (gate.Outcome != CodeOutcome.Accepted)
                    return gate;
            }

            if (!m_keys.TryOpen(user, row.Cipher, row.Nonce, row.KeyId, out byte[] secret))
                return new CodeCheck(CodeOutcome.Unreadable);

            try
            {
                CodeOutcome outcome = CodeOutcome.Wrong;
                if (recovery)
                {
                    if (m_store.UseRecoveryCode(user, m_keys.RecoveryHashes(user, normalised)))
                        outcome = CodeOutcome.AcceptedRecovery;
                }
                else if (normalised != null && IsCode(normalised))
                {
                    if (Totp.TryMatch(secret, normalised, m_clock.GetUtcNow().ToUnixTimeSeconds(), row.LastStep, out long step) && m_store.AcceptStep(user, step))
                        outcome = CodeOutcome.Accepted;
                }

                if (outcome == CodeOutcome.Wrong)
                {
                    if (recovery)
                        CountPair(pair);   // the code of the clock was counted by the gate, before the guess
                    Wrong(user);
                    return new CodeCheck(CodeOutcome.Wrong);
                }

                Right(user, pair, row);
                if (!m_keys.IsCurrent(row.KeyId))
                    Reseal(user, row, secret);
                return new CodeCheck(outcome);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        private static string PairKey(Guid user, IPAddress address)
        {
            return "twofactor:pair:" + SubjectHash(user) + ":" + LoginThrottle.AddressPart(address);
        }

        // One more try from this address for this account, counted after the guess (a recovery code's, or a remembered computer's). Best effort: the answer was decided already.
        private void CountPair(string pairKey)
        {
            try
            {
                m_counters.IncrementAsync(pairKey, PairWindow).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // A counter that cannot count is not a reason to answer a different thing.
            }
        }

        // The checks that come before a code is looked at: a lock, then this address's count.
        private CodeCheck Gate(Guid user, TwoFactorRow row, IPAddress address, out string pairKey)
        {
            pairKey = PairKey(user, address);
            if (row.LockedUntil > row.Now)
                return new CodeCheck(CodeOutcome.Locked, TimeSpan.FromSeconds(row.LockedUntil - row.Now));

            try
            {
                (long count, TimeSpan retryAfter) = m_counters.IncrementAsync(pairKey, PairWindow).GetAwaiter().GetResult();
                if (count > PairLimit)
                    return new CodeCheck(CodeOutcome.AddressRefused, retryAfter > TimeSpan.Zero ? retryAfter : PairWindow);
            }
            catch (Exception)
            {
                return new CodeCheck(CodeOutcome.Unavailable);
            }

            return new CodeCheck(CodeOutcome.Accepted);
        }

        // A wrong code: it counts against the account, and the tenth in an hour locks the second factor.
        private void Wrong(Guid user)
        {
            try
            {
                string key = "twofactor:account:" + SubjectHash(user);
                string dayKey = "twofactor:day:" + SubjectHash(user);
                (long count, _) = m_counters.IncrementAsync(key, AccountWindow).GetAwaiter().GetResult();
                // The daily cap (the owner's decision of 2026-12-11): ten wrong answers in 24 hours lock the account however slowly they come, so an attacker that stays just under the hour's ten gets ten a day, not
                // two hundred. The day's count is not cleared by a right code (it is the last day's wrong answers, whoever gave them); the lock clears both counts, as the hour's limit clears its own.
                (long dayCount, _) = m_counters.IncrementAsync(dayKey, AccountDayWindow).GetAwaiter().GetResult();
                if (count >= AccountLimit || dayCount >= AccountDayLimit)
                {
                    m_store.Lock(user, LockBaseSeconds, LockMaxSeconds, LockDecaySeconds);
                    m_counters.ResetAsync(key).GetAwaiter().GetResult();
                    m_counters.ResetAsync(dayKey).GetAwaiter().GetResult();
                }
            }
            catch (Exception)
            {
                // The code was wrong and is answered as wrong. A counter that cannot count cannot lock; the next check meets the same counters and fails closed at its first step.
            }
        }

        private void Right(Guid user, string pairKey, TwoFactorRow row)
        {
            try
            {
                m_counters.ResetAsync(pairKey).GetAwaiter().GetResult();
                m_counters.ResetAsync("twofactor:account:" + SubjectHash(user)).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // Forgetting failures is best effort: a right code was already accepted.
            }

            if (row.LockLevel > 0)
                m_store.ClearLock(user);
        }

        // A row sealed under the previous key is sealed again under the current one, so that the next copy of the user server that has only the new key reads it. Best effort: the code was accepted.
        private void Reseal(Guid user, TwoFactorRow row, byte[] secret)
        {
            try
            {
                SealedSecret again = m_keys.Seal(user, secret);
                m_store.Reseal(user, row.KeyId, again.Cipher, again.Nonce, again.KeyId);
            }
            catch (Exception)
            {
                // The row stays under the previous key, which still reads it.
            }
        }

        private static string SubjectHash(Guid user)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes("twofactor\0" + user.ToString("D"))), 0, 16);
        }

        // ---- input ----

        // Spaces and dashes are dropped and letters made capital; null when there is nothing to look at.
        private static string Normalise(string input)
        {
            if (String.IsNullOrEmpty(input) || input.Length > 64)
                return null;
            StringBuilder text = new StringBuilder(input.Length);
            foreach (char c in input)
            {
                if (c == ' ' || c == '-' || c == '\t')
                    continue;
                text.Append(Char.ToUpperInvariant(c));
            }
            return text.Length == 0 ? null : text.ToString();
        }

        private static bool IsCode(string normalised)
        {
            return normalised.Length == Totp.Digits && normalised.All(c => c >= '0' && c <= '9');
        }

        private static bool IsRecoveryCode(string normalised)
        {
            return normalised.Length == 16 && normalised.All(c => (c >= 'A' && c <= 'Z') || (c >= '2' && c <= '7'));
        }

        // ---- recovery codes ----

        private string[] NewCodes(Guid user, out string[] hashes)
        {
            string[] shown = new string[RecoveryCodeCount];
            hashes = new string[RecoveryCodeCount];
            for (int i = 0; i < shown.Length; i++)
            {
                string code = Totp.Base32(RandomNumberGenerator.GetBytes(10));
                shown[i] = Group(code);
                hashes[i] = m_keys.RecoveryHashes(user, code)[0];
            }
            return shown;
        }

        /// <summary>
        /// Makes ten new recovery codes for an account whose second factor is on, replacing every old one (the used ones too), and returns them: the only time they are shown. Null when the second factor is not on. The caller
        /// has asked the password and a code first.
        /// </summary>
        public string[] NewRecoveryCodes(Guid user)
        {
            TwoFactorRow row = m_store.Get(user);
            if (row == null || row.Confirmed == 0)
                return null;

            string[] shown = NewCodes(user, out string[] hashes);
            m_store.ReplaceRecoveryCodes(user, hashes, m_keys.CurrentId);
            return shown;
        }

        private static string Group(string code)
        {
            return code.Substring(0, 4) + "-" + code.Substring(4, 4) + "-" + code.Substring(8, 4) + "-" + code.Substring(12, 4);
        }

        // ---- turning off ----

        /// <summary>Removes the row, the recovery codes and the remembered computers. False when the account had no second factor.</summary>
        public bool TurnOff(Guid user)
        {
            return m_store.Delete(user);
        }

        // ---- remembered computers ----

        /// <summary>
        /// Remembers a computer after a login that passed the second factor: returns the device value (64 hex characters, 256 bits of randomness) the viewer keeps and sends again, or null when the grid remembers
        /// nothing (<c>remember_days</c> 0). The server keeps the SHA-256 of the value and a keyed hash of the viewer's machine value (none when the viewer sent no machine value or an all-zero one: it binds nothing).
        /// </summary>
        public string RememberComputer(Guid user, string mac, string viewer)
        {
            if (m_rememberDays <= 0)
                return null;

            byte[] raw = RandomNumberGenerator.GetBytes(32);
            string value = Convert.ToHexStringLower(raw);
            string tokenHash = Convert.ToHexStringLower(SHA256.HashData(raw));
            string machineHash = BindsNothing(mac) ? String.Empty : m_keys.MachineHashes(user, mac.Trim().ToLowerInvariant())[0];
            m_store.AddComputer(user, tokenHash, machineHash, viewer, m_rememberDays);
            return value;
        }

        /// <summary>
        /// <see cref="CheckComputer"/> with the guess limits (L1 of the C5 review): a presented value that is not one of the account's computers, or is one for another machine, is a wrong try. It counts in the same per
        /// address counter and the same per account counter as a wrong code (so an address that has spent its five tries is refused here too, <see cref="CodeOutcome.AddressRefused"/>, and ten in an hour lock the
        /// second factor), because the machine value (an MD5 of a hardware address) is guessable by someone who holds a copied value. A right pair is <see cref="CodeOutcome.Accepted"/> and counts nothing, and is not
        /// affected by the lock (ADR 0051 decision 12.7). A value that is not 64 hexadecimal characters is <see cref="CodeOutcome.Wrong"/> and counts nothing (it is never looked up). A counter store that is away
        /// does not refuse a remembered computer (the value is 256 bits; the counters only limit the machine value's guesses). A database that fails throws.
        /// </summary>
        public CodeCheck VerifyComputer(Guid user, string deviceValue, string mac, IPAddress address)
        {
            if (!LooksLikeDeviceValue(deviceValue))
                return new CodeCheck(CodeOutcome.Wrong);

            string pairKey = PairKey(user, address);
            try
            {
                if (m_counters.GetAsync(pairKey).GetAwaiter().GetResult() >= PairLimit)
                    return new CodeCheck(CodeOutcome.AddressRefused, PairWindow);
            }
            catch (Exception)
            {
                // The counters are away: the value is still checked.
            }

            if (CheckComputer(user, deviceValue, mac))
                return new CodeCheck(CodeOutcome.Accepted);

            CountPair(pairKey);
            Wrong(user);
            return new CodeCheck(CodeOutcome.Wrong);
        }

        /// <summary>
        /// Whether <paramref name="deviceValue"/> (the <c>mfa_hash</c> a viewer sent) is a computer this account remembers, for the machine value <paramref name="mac"/> the viewer sent now: the value is 64 hexadecimal characters
        /// (anything else is no computer and nothing is looked up), its SHA-256 is found among the account's computers that have not lapsed, and the computer either bound no machine value or bound this one (under the current key
        /// or the previous one). A viewer that sends no machine value, or an all-zero one, passes only a computer that bound none. A store that fails throws: a failure is never "not remembered" and never "remembered".
        /// </summary>
        public bool CheckComputer(Guid user, string deviceValue, string mac)
        {
            if (!LooksLikeDeviceValue(deviceValue))
                return false;

            byte[] raw = Convert.FromHexString(deviceValue);
            string tokenHash = Convert.ToHexStringLower(SHA256.HashData(raw));
            string[] machineHashes = BindsNothing(mac) ? Array.Empty<string>() : m_keys.MachineHashes(user, mac.Trim().ToLowerInvariant());
            return m_store.UseComputer(user, tokenHash, machineHashes);
        }

        /// <summary>True for a text of the shape of a device value: exactly 64 hexadecimal characters. Anything else is no computer, is never looked up and counts nothing.</summary>
        public static bool LooksLikeDeviceValue(string deviceValue)
        {
            return deviceValue != null && deviceValue.Length == 64 && deviceValue.All(Uri.IsHexDigit);
        }

        /// <summary>How many accounts have a confirmed second factor.</summary>
        public int ConfirmedCount()
        {
            return (int)Math.Min(m_store.CountConfirmed(), int.MaxValue);
        }

        /// <summary>The accounts that have a confirmed second factor.</summary>
        public System.Collections.Generic.IReadOnlyList<Guid> ConfirmedAccounts()
        {
            return m_store.ConfirmedAccounts();
        }

        private static bool BindsNothing(string mac)
        {
            return String.IsNullOrWhiteSpace(mac) || mac.All(c => c == '0' || c == ':' || c == '-' || Char.IsWhiteSpace(c));
        }

        public System.Collections.Generic.IReadOnlyList<RememberedComputer> Computers(Guid user)
        {
            return m_store.Computers(user);
        }

        public bool ForgetComputer(Guid user, Guid id)
        {
            return m_store.ForgetComputer(user, id);
        }

        public int ForgetComputers(Guid user)
        {
            return m_store.ForgetComputers(user);
        }
    }
}
