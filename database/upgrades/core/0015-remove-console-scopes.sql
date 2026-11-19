-- Core upgrade 15: the remote console's two scopes are removed (handoff brief 43 stage 5, ADR 0019 Amendment 2, ADR 0037 decision 14).
--
-- The admin API has no console routes any more: every operator task has a typed route with a scope of its own, and the local console is the developer's tool at a terminal. The two
-- scopes that guarded the console, `console:execute` (which was equivalent to every other scope) and `console:read`, are no longer scopes: no route asks for either and no account may
-- hold one. Core upgrade 7 granted both to every account of god level 250 or more, once, so that the website toolkit's grid manager kept its access until the typed routes existed.
--
-- What it does to existing data, and only this: it DELETES every row that names either scope from
--
--   adminapi_account_scopes        the scopes each account was granted
--   adminapi_role_template_scopes  the scopes of each custom role template
--
-- Nothing else changes: no table, no column, no other grant and no template of its own (the two built-in templates are in the code). It cannot revoke a token (a token is in the shared
-- store, not here): a token issued before this upgrade that still names one of the scopes keeps working for the scopes it has left, and is read back without them (the process logs each
-- removed name once); make a new service token with the typed routes' scopes (docs/website-toolkit/admin-api.md). A grant row it did not find (a hand-written one) is read by the API
-- as a name this version does not know and ignored, naming it once in the log.
-- Safe to run more than once: a second run finds no row to delete.

DELETE FROM `adminapi_account_scopes` WHERE `scope` IN ('console:execute', 'console:read');
DELETE FROM `adminapi_role_template_scopes` WHERE `scope` IN ('console:execute', 'console:read');
