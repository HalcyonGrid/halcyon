# 0021. Passwords are stored with Argon2id, upgraded on login

- Status: Accepted (decided; the library and parameters proven by a spike; implemented by handoff brief 13; point 6 amended 2026-11-15, see below)
- Date: 2026-11-12
- Refines: 0019 and 0020 (their login and account code uses the verifier defined here; 0020's deferral of a stronger hash is lifted)

## Context

User accounts keep `passwordHash varchar(32)` and `passwordSalt varchar(32)` in the `users` table. The hash is `md5(md5(password) + ":" + salt)` in lower-case hex. MD5 is cheap to attack: anyone who obtains a copy of the table can test billions of guesses a second.

What the viewer contributes, checked in `OpenSim/Framework/Communications/Services/LoginService.cs` (`AuthenticateUser`): a stock viewer never sends the password itself. It sends `$1$` followed by the **unsalted MD5 of the password**, computed on the client. Web-login forms may send the password in the clear, which the server then MD5s into the same form. So the server only ever works with `md5(password)`, and the viewer knows nothing about how the server stores it: the stored scheme is entirely the server's choice, as long as it can verify from that value.

Two problems found in the same function:

1. It accepts `profile.PasswordHash.Equals(password)`, that is, a **client that sends the stored hash itself is accepted**. This exists for old accounts whose stored hash is an unsalted `md5(password)`, but it also means that anyone who can read the table (a SQL injection, a leaked backup) can log in as any such user without cracking anything.
2. All accounts share the weakest scheme; there is no way to raise the cost over time.

Constraints from ADR 0018: website toolkits register accounts by inserting a `users` row with the old formula, reset passwords by writing a new old-style hash and salt, test `Length(passwordHash) > 31` to find real accounts, and use `passwordHash = 'NoPass'` and `email = passwordSalt` as blocked-account markers. These keep working, and external writes must still take effect.

## Decision

1. **The login secret is `md5(password)` as lower-case hex**, because that is all stock viewers send. Plain-text arrivals (the account API, web login, future clients) are MD5'd into the same form first, so one stored hash verifies every path. This costs nothing against offline guessing: an attacker has to guess a password, which is cheap to MD5, and then pay for the slow hash, which is where all the protection comes from. A future client that sends the plain password over TLS can use a second scheme number (below) without touching the first.
2. **The stored form is Argon2id** (RFC 9106) over the login secret, with a random 16-byte salt per account, as a PHC-format string (`$argon2id$v=19$m=…,t=…,p=…$salt$hash`), so the cost parameters travel with each hash. **Default parameters: 19 MiB memory, 2 iterations, parallelism 1** (the OWASP minimum recommendation), configurable in the new configuration layer (ADR 0016). A successful login whose stored parameters are below the configured ones re-hashes and stores the stronger result.
3. **Library: `BouncyCastle.Cryptography`** (2.7.0, released 2026-07-30, not archived): pure managed code with no native binaries, so it runs identically on the Windows and Linux servers Halcyon grids use, and it implements Argon2id. A hand-written PHC encoder and decoder (about forty lines, tested) wraps it. Other candidates were checked: Geralt and NSec are maintained but depend on native libsodium; Konscious.Security.Cryptography (2024) and Isopoh.Cryptography.Argon2 (2023) are older.
4. **Storage is additive, in the same table:** `passwordHash2 varchar(255)` (the PHC string), `passwordScheme tinyint` (1 = Argon2id over `md5(password)`; room for a later scheme) and `passwordMarker char(32)`, all nullable. **No existing column changes meaning or type.**
5. **Upgrade on login, with external writers still honoured.** On the first successful login with the legacy formula the server computes the Argon2id hash, stores it, and **overwrites `passwordHash` with a random 32-character hex placeholder** which it also records in `passwordMarker`. The placeholder is not derived from the password, cannot be used as a credential, and keeps the `Length(passwordHash) > 31` test of existing websites true. Verification order: blocked-account markers first (`NoPass`, `email = passwordSalt`); then, if `passwordHash2` is present **and `passwordHash` equals `passwordMarker`**, verify against the Argon2id hash only; if `passwordHash` differs from the marker, an external program wrote a new legacy hash (a website's reset), so verify the legacy formula, and on success upgrade again, discarding the stale Argon2id hash. This makes a website's password reset take effect immediately and never leaves two different passwords valid.
6. **The pass-the-hash clause is removed.** The unsalted legacy form `md5(password)` is still verified, but **only when `passwordSalt` is empty** (the case it was written for), through the same upgrade path, and the comparison for every form is constant-time (`CryptographicOperations.FixedTimeEquals`). Stored hashes, new or old, are never accepted as credentials.
7. **Migration is by login, never in bulk**, because only a user who logs in reveals the secret. A configuration setting `legacy_password_hashes` = `allow` (default) or `deny` lets an operator, once most active users have logged in, refuse accounts that still have only a legacy hash and require a reset; `halcyon-admin` reports how many accounts are still legacy. Accounts created by the account API (ADR 0020) get Argon2id from the start and a placeholder legacy hash.
8. **Operational safety.** Concurrent hashing is capped by a semaphore (default: the processor count) because each hash uses memory; unknown accounts run a dummy hash so response time does not reveal whether a name exists; no secret, hash or salt is ever logged.
9. **Not included:** a server-side secret (pepper), changing the viewer protocol, the web-login key mechanism (`WebLoginKey`), and throttling of viewer logins (the admin API's throttle, ADR 0019, is extended to them in brief 10).

## Consequences

- A copied `users` table no longer yields passwords to a GPU in an afternoon, and no longer yields instant logins. Accounts that never log in again stay on MD5 until the operator chooses to deny them.
- The `users` table gains three nullable columns; existing software keeps working, including its resets and its blocked-account markers.
- Logging in costs about 100 ms of CPU and 19 MiB of memory per attempt (spike, below), so the semaphore bounds memory during a login storm.
- A website that **verifies** passwords itself with the old formula (the common toolkit does not; it only writes hashes) would stop being able to, after an account is upgraded, because the placeholder is not a hash. That is intended; it is listed in the upgrade guide for toolkit authors.
- The viewer protocol still reveals `md5(password)` on the wire to anyone who can read it, as it always has; TLS on the login URL is the mitigation and is documented.

## Evidence

- `OpenSim/Framework/Communications/Services/LoginService.cs` lines 764 to 783 (`AuthenticateUser`); `OpenSim/Framework/Communications/UserProfileManager.cs` (hash creation); `bin/halcyon-core-base.sql` (`users`: `passwordHash varchar(32)`, `passwordSalt varchar(32)`).
- The website toolkit (read 2026-11-12): `Register.aspx.vb` (formula), `ConfirmReset.aspx.vb` (reset writes hash and salt), `Viewer.aspx.vb` (`Length(PasswordHash)>31`), `Administration/UserSelect.aspx.vb` (markers).
- Spike, 2026-11-12 (throwaway console program, net11.0, BouncyCastle.Cryptography 2.7.0): the RFC 9106 section 5.3 Argon2id test vector reproduces exactly; hashing a viewer-style secret costs about 102 ms at 19 MiB and 2 iterations, 130 ms at 45 MiB and 1, 474 ms at 64 MiB and 3 (one thread, development machine).
- Package checks, 2026-11-12: BouncyCastle.Cryptography 2.7.0 (2026-07-30; bcgit/bc-csharp pushed 2026-10-30); Geralt 4.5.0 (2026-10-31); NSec 26.4.0 (2026-04-30); Konscious 1.3.1 (2024-06); Isopoh 2.0.0 (2023-08).
- Related: 0018, 0019, 0020, handoff brief 13.

## Amendment (2026-11-15, the owner, after the implementation)

Point 6 allowed the unsalted legacy form `md5(password)` when `passwordSalt` is empty. Building it showed that the form cannot be told from what
a website toolkit writes: the toolkit registers every account with an empty salt, as `md5(md5(password) + ":")`. For all of those accounts the
clause accepted the stored hash as the credential until the owner's first login, and a login that way stored Argon2id over the hash, locking the
owner out. **The owner decided that no site is to be left with that hole: the unsalted form is no longer verified.** The only legacy form is
`md5(secret + ":" + salt)`, with an empty salt as the toolkit writes it. An account that really stores a bare `md5(password)` is refused until an
operator resets its password (`reset user password`). Point 6's other rules stand: no stored value is a credential, comparisons are constant-time.
Toolkit authors should write a non-empty salt from now on (the upgrade guide, handoff brief 09 part 2, supplies the change); the verifier accepts either.
