-- Core upgrade 10: the instant-message bridge's view of an account's state (handoff brief 41, review of session B, finding 1b; ADR messaging/0001).
--
-- The bridge needs to know an avatar's name words and whether the grid's own rule calls the account blocked. It used to read `users.passwordHash`, `passwordSalt` and `email` for that and hand
-- them to `PasswordVerifier.IsBlocked`, which put a grant on password hashes in a process that talks to the XMPP server. This view computes the rule in the database instead, so the bridge's
-- account is granted `SELECT` on the view and on `im_links` and nothing on `users`:
--
--   UUID, username, lastname   the account's id and its two name words, as `users` holds them.
--   blocked                    1 when the grid's rule says the account cannot log in, else 0; EXACTLY `PasswordVerifier.IsBlocked(passwordHash, passwordSalt, email)`:
--                                passwordHash is the website toolkit's marker `NoPass`, byte for byte (case, spaces and accents count), OR
--                                passwordSalt is not empty and equals the email, byte for byte.
--                              The rule is `string ==` and `string.Equals(..., Ordinal)`, so the columns are cast to binary: the column collations (case and accent insensitive, trailing
--                              spaces ignored) must not decide it. A NULL email is never equal to a salt, as in the code. `ImAccountStateViewTests` runs the view and the verifier over a table
--                              of rows and fails when they differ.
--
-- The view is `SQL SECURITY DEFINER` (the default): it reads `users` as the account that ran this upgrade, so the bridge's account needs no grant on that table. Nothing existing is changed and
-- no row is written; `CREATE OR REPLACE` makes the script safe to run twice. If `PasswordVerifier.IsBlocked` ever changes, this view and its test change in the same commit.

CREATE OR REPLACE SQL SECURITY DEFINER VIEW `im_account_state` AS
SELECT
  `UUID`,
  `username`,
  `lastname`,
  IF(CAST(`passwordHash` AS BINARY) = CAST('NoPass' AS BINARY)
     OR (LENGTH(`passwordSalt`) > 0 AND CAST(`passwordSalt` AS BINARY) = CAST(`email` AS BINARY)), 1, 0) AS `blocked`
FROM `users`;
