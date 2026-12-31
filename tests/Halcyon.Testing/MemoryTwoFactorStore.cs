using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;

namespace Halcyon.Testing
{
    /// <summary>
    /// The three tables of two-factor login in memory (ADR 0051 decisions 12 and 15): the same contract as <see cref="AccountTwoFactorStore"/>, for the tests of the layers above it (the service, the account service, the admin
    /// routes, later the login). Every "once" is the same conditional rule the SQL has, under one lock. The store's own SQL is tested against MySQL (<c>AccountTwoFactorStoreTests</c>).
    /// </summary>
    public sealed class MemoryTwoFactorStore : AccountTwoFactorStore
    {
        private sealed class Row
        {
            public byte[] Cipher;
            public byte[] Nonce;
            public string KeyId;
            public long Created;
            public long Confirmed;
            public long LastStep;
            public int LockLevel;
            public long LockedUntil;
        }

        private sealed class Computer
        {
            public Guid Id;
            public Guid User;
            public string TokenHash;
            public string MachineHash;
            public string Viewer;
            public long Created;
            public long Expires;
            public long LastUsed;
        }

        private readonly Dictionary<Guid, Row> m_rows = new Dictionary<Guid, Row>();
        private readonly Dictionary<Guid, Dictionary<string, long>> m_codes = new Dictionary<Guid, Dictionary<string, long>>();
        private readonly Dictionary<Guid, Dictionary<string, string>> m_codeKeys = new Dictionary<Guid, Dictionary<string, string>>();
        private readonly List<Computer> m_computers = new List<Computer>();
        private readonly object m_lock = new object();

        /// <summary>The database's clock, in seconds since the epoch; a test moves it.</summary>
        public long Now { get; set; } = 1800000000;

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public Exception Fails { get; set; }

        /// <summary>Makes only <see cref="CountConfirmed"/> fail, as a count that cannot be read while single rows still can.</summary>
        public Exception CountFails { get; set; }

        /// <summary>Every call that read a row: a test of "not asked" counts these.</summary>
        public int Reads { get; private set; }

        /// <summary>Every call of <see cref="UseComputer"/>: a test of "a value that is no device value looks nothing up" counts these.</summary>
        public int ComputerChecks { get; private set; }

        /// <summary>Every call of <see cref="CountConfirmed"/>: a test of "with the switch on nothing is asked" counts these.</summary>
        public int ConfirmedChecks { get; private set; }

        /// <summary>The stored hashes of an account's recovery codes (what a database reader sees), used or not.</summary>
        public IReadOnlyList<string> CodeHashes(Guid user)
        {
            lock (m_lock)
                return m_codes.TryGetValue(user, out Dictionary<string, long> codes) ? codes.Keys.ToArray() : Array.Empty<string>();
        }

        /// <summary>A copy of the stored row as it is (the sealed secret and its state), or null: for a test that moves a row to another account.</summary>
        public void Copy(Guid from, Guid to)
        {
            lock (m_lock)
            {
                Row row = m_rows[from];
                m_rows[to] = new Row { Cipher = row.Cipher, Nonce = row.Nonce, KeyId = row.KeyId, Created = row.Created, Confirmed = row.Confirmed, LastStep = row.LastStep };
            }
        }

        /// <summary>Sets the time a lock ends, as a test that lets one pass does.</summary>
        public void SetLockedUntil(Guid user, long until)
        {
            lock (m_lock)
                m_rows[user].LockedUntil = until;
        }

        private void Check()
        {
            if (Fails != null)
                throw Fails;
        }

        public override TwoFactorRow Get(Guid user)
        {
            lock (m_lock)
            {
                Check();
                Reads++;
                return m_rows.TryGetValue(user, out Row row)
                    ? new TwoFactorRow(user, row.Cipher, row.Nonce, row.KeyId, row.Created, row.Confirmed, row.LastStep, row.LockLevel, row.LockedUntil, Now)
                    : null;
            }
        }

        public override bool Begin(Guid user, byte[] cipher, byte[] nonce, string keyId)
        {
            lock (m_lock)
            {
                Check();
                if (m_rows.TryGetValue(user, out Row existing) && existing.Confirmed != 0)
                    return false;
                m_rows[user] = new Row { Cipher = cipher, Nonce = nonce, KeyId = keyId, Created = Now };
                return true;
            }
        }

        public override bool Confirm(Guid user, byte[] nonce, long step, IReadOnlyList<string> recoveryHashes, string keyId = "")
        {
            lock (m_lock)
            {
                Check();
                if (!m_rows.TryGetValue(user, out Row row) || row.Confirmed != 0 || !row.Nonce.SequenceEqual(nonce))
                    return false;
                row.Confirmed = Now;
                row.LastStep = step;
                m_codes[user] = recoveryHashes.ToDictionary(h => h, _ => 0L);
                m_codeKeys[user] = recoveryHashes.ToDictionary(h => h, _ => keyId ?? "");
                return true;
            }
        }

        public override bool AcceptStep(Guid user, long step)
        {
            lock (m_lock)
            {
                Check();
                if (!m_rows.TryGetValue(user, out Row row) || row.Confirmed == 0 || row.LastStep >= step)
                    return false;
                row.LastStep = step;
                return true;
            }
        }

        public override bool Reseal(Guid user, string fromKeyId, byte[] cipher, byte[] nonce, string keyId)
        {
            lock (m_lock)
            {
                Check();
                if (!m_rows.TryGetValue(user, out Row row) || row.KeyId != fromKeyId)
                    return false;
                row.Cipher = cipher;
                row.Nonce = nonce;
                row.KeyId = keyId;
                return true;
            }
        }

        public override long Lock(Guid user, int baseSeconds, int maxSeconds, int decaySeconds = 0)
        {
            lock (m_lock)
            {
                Check();
                if (!m_rows.TryGetValue(user, out Row row) || row.LockedUntil > Now)
                    return 0;
                // The same rule as the SQL: the level falls one step for each whole decay period since the last lock ended, then rises by one.
                long decayed = decaySeconds > 0 ? (Now - row.LockedUntil) / decaySeconds : 0;
                int level = (int)Math.Max(0, row.LockLevel - decayed);
                long duration = Math.Min((long)baseSeconds * (1L << Math.Min(level, 16)), maxSeconds);
                row.LockedUntil = Now + duration;
                row.LockLevel = level + 1;
                return row.LockedUntil;
            }
        }

        public override void ClearLock(Guid user)
        {
            lock (m_lock)
            {
                Check();
                if (m_rows.TryGetValue(user, out Row row))
                {
                    row.LockLevel = 0;
                    row.LockedUntil = 0;
                }
            }
        }

        public override bool Delete(Guid user)
        {
            lock (m_lock)
            {
                Check();
                bool had = m_rows.Remove(user);
                m_codes.Remove(user);
                m_codeKeys.Remove(user);
                m_computers.RemoveAll(c => c.User == user);
                return had;
            }
        }

        public override void ReplaceRecoveryCodes(Guid user, IReadOnlyList<string> hashes, string keyId = "")
        {
            lock (m_lock)
            {
                Check();
                m_codes[user] = hashes.ToDictionary(h => h, _ => 0L);
                m_codeKeys[user] = hashes.ToDictionary(h => h, _ => keyId ?? "");
            }
        }

        public override bool UseRecoveryCode(Guid user, IReadOnlyList<string> hashes)
        {
            lock (m_lock)
            {
                Check();
                if (!m_codes.TryGetValue(user, out Dictionary<string, long> codes))
                    return false;
                foreach (string hash in hashes)
                {
                    if (codes.TryGetValue(hash, out long used) && used == 0)
                    {
                        codes[hash] = Now;
                        return true;
                    }
                }
                return false;
            }
        }

        public override int UnusedRecoveryCodes(Guid user)
        {
            lock (m_lock)
            {
                Check();
                return m_codes.TryGetValue(user, out Dictionary<string, long> codes) ? codes.Count(c => c.Value == 0) : 0;
            }
        }

        public override IReadOnlyDictionary<string, int> UnusedRecoveryCodesByKey(Guid user)
        {
            lock (m_lock)
            {
                Check();
                Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
                if (m_codes.TryGetValue(user, out Dictionary<string, long> codes) && m_codeKeys.TryGetValue(user, out Dictionary<string, string> keys))
                {
                    foreach (KeyValuePair<string, long> code in codes.Where(c => c.Value == 0))
                    {
                        string key = keys.TryGetValue(code.Key, out string id) ? id : "";
                        counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
                    }
                }
                return counts;
            }
        }

        public override Guid AddComputer(Guid user, string tokenHash, string machineHash, string viewer, int days)
        {
            lock (m_lock)
            {
                Check();
                Computer computer = new Computer { Id = Guid.NewGuid(), User = user, TokenHash = tokenHash, MachineHash = machineHash, Viewer = viewer, Created = Now, Expires = Now + days * 86400L, LastUsed = Now };
                m_computers.Add(computer);
                foreach (Computer old in m_computers.Where(c => c.User == user).OrderByDescending(c => c.Created).ThenByDescending(c => c.LastUsed).Skip(MaxComputers).ToList())
                    m_computers.Remove(old);
                return computer.Id;
            }
        }

        public override IReadOnlyList<RememberedComputer> Computers(Guid user)
        {
            lock (m_lock)
            {
                Check();
                return m_computers.Where(c => c.User == user && c.Expires > Now).OrderByDescending(c => c.Created)
                    .Select(c => new RememberedComputer(c.Id, c.Viewer, c.Created, c.Expires, c.LastUsed)).ToArray();
            }
        }

        public override bool ForgetComputer(Guid user, Guid id)
        {
            lock (m_lock)
            {
                Check();
                return m_computers.RemoveAll(c => c.User == user && c.Id == id) > 0;
            }
        }

        public override int ForgetComputers(Guid user)
        {
            lock (m_lock)
            {
                Check();
                return m_computers.RemoveAll(c => c.User == user);
            }
        }

        public override bool UseComputer(Guid user, string tokenHash, IReadOnlyList<string> machineHashes)
        {
            lock (m_lock)
            {
                Check();
                ComputerChecks++;
                Computer computer = m_computers.FirstOrDefault(c => c.User == user && c.TokenHash == tokenHash && c.Expires > Now
                    && (string.IsNullOrEmpty(c.MachineHash) || machineHashes.Contains(c.MachineHash)));
                if (computer == null)
                    return false;
                computer.LastUsed = Now;
                return true;
            }
        }

        public override long CountConfirmed()
        {
            lock (m_lock)
            {
                Check();
                ConfirmedChecks++;
                if (CountFails != null)
                    throw CountFails;
                return m_rows.Values.Count(r => r.Confirmed != 0);
            }
        }

        public override IReadOnlyList<Guid> ConfirmedAccounts()
        {
            lock (m_lock)
            {
                Check();
                return m_rows.Where(r => r.Value.Confirmed != 0).Select(r => r.Key).OrderBy(g => g).ToArray();
            }
        }
    }
}
