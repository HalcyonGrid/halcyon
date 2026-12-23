# halcyon-admin: the admin API's command-line client

For grid operators. `halcyon-admin` talks to the [admin API](admin-api.md) of a Halcyon process over HTTP: it logs in, makes and revokes tokens, creates and manages
accounts, gives and takes access, defines regions and makes a region process's token, and lists and revokes the instant-message bridge's links. It is a client and
nothing else: it has no database access and no web interface (the command line and `GET /v1/openapi.json` are the interface; a website or a GUI is a toolkit's job).
It ships in the release archives (`halcyon-admin`, `halcyon-admin.exe`), in the `halcyon-tools` image
([containers.md](containers.md)), and runs from a checkout with `mise run admin -- <arguments>`.

Setting up a grid from nothing is `halcyon-admin grid init` ([setting-up-a-grid.md](setting-up-a-grid.md)): it works on the database and writes files, so it is the one command that is not a request to the API and takes no `--url` or token. It makes the first
administrator, which is the one thing the API cannot do for itself; after that everything below works through the API. (From a running server the first administrator can also get access with
`hc-database --access-apply administrator --account "First Last"` ([admin-api.md](admin-api.md#what-a-login-gets)).)

**There is no bootstrap token file**: the API consumes no one-time token at first start. `grid init` creates the first administrator's account and applies the `administrator` role template to it through the access data layer (the library behind `hc-database`'s access commands, in direct database mode), and the operator then runs `halcyon-admin login`; a region process's `region:self` token is made afterwards with `region token`, which is why `grid init` prints those two commands and does not run them (a token needs a running user server).

## Where it connects, and who it is

| What | Option | Variable | Default |
| --- | --- | --- | --- |
| The API's address | `--url URL` | `HALCYON_ADMIN_URL` | `http://127.0.0.1:9701` (the API's default listen address) |
| The token | `--token-file FILE` or `--token TOKEN` | `HALCYON_ADMIN_TOKEN`, or `HALCYON_ADMIN_TOKEN_FILE` for a file | asked for at a terminal, without echo |

Each process has its own API and listener: the user server serves login, tokens, accounts, access and region definitions; the instant-message bridge serves `im` on its own
address. Point `--url` at the process whose routes you mean (`halcyon-admin capabilities` lists what the one you reached serves). A path in the address (a reverse proxy's
prefix) is kept. The address must be an `http` or `https` address with **no credentials, query or fragment** (refused otherwise); an `http` address that is not this machine
gets one warning, because the token crosses the network in the clear. The tool never follows a redirect (the token would go with it).

**Certificates and proxies.** An `https` address is checked against the system's trusted authorities. .NET honours `SSL_CERT_FILE` and `SSL_CERT_DIR` on Linux and macOS, so an API behind a private CA works today: point one of them at the CA's certificate (a file of PEM certificates, or a directory of them) in the environment of the command. There is **no `--insecure` option and none that turns certificate checking off, and there never will be**, and the tool **never reads a proxy from the environment** (`HTTP_PROXY`, `HTTPS_PROXY` and the like are ignored; it connects directly): a token must go only where you said. An operator who must cross a proxy puts a TLS-terminating reverse proxy in front of the API instead.

**A token is a secret and is never an option value, with one exception.** In order of preference: `--token-file` (a file only you can read; one line; `-` is standard input) or
`HALCYON_ADMIN_TOKEN_FILE`; the environment variable `HALCYON_ADMIN_TOKEN`; the prompt. `--token TOKEN` works but warns once, because a command line is visible in
process lists and shell history. A token file that group or others can read or change is **refused** (exit 2, nothing sent: `chmod 600` it); a password file that others can read gets a warning. A token is sent only to the routes that need one, only in
`Authorization: Bearer`, and is never printed, logged or put in an error. Passwords are never an option value at all: `login`, `user create` and `user passwd` ask at the
terminal without echo (twice, when you are choosing one), or read the variable named by `--password-env NAME`, or the file named by `--password-file FILE` (`-` is standard input).

### Getting a token

**An account with a second factor** (two-factor login on, [getting-in.md](getting-in.md#two-factor-login)) is asked for a code after the password. Like the password, the code is never an option's value: give `--code-env VAR` (the variable that holds it) or `--code-file FILE` (`-` is standard input), or leave both out and, when the grid answers `second_factor_required` and there is a terminal, `login` asks `Code:` without echo and sends the login **once** more (the password is not asked again; a wrong code is a refusal, never a loop). With no terminal the refusal says to give `--code-env` or `--code-file`. A recovery code works in place of a code. A login for an account without a second factor sends no code at all.

```sh
# A login token (an hour idle, twelve in all). Standard output is the token and nothing else:
export HALCYON_ADMIN_TOKEN=$(halcyon-admin login --name "Grid Owner")

# Into a file only you can read (mode 0600, written before the request, so a path that cannot be used is found before a token exists):
halcyon-admin login --name "Grid Owner" --token-out ~/.halcyon-token
halcyon-admin --token-file ~/.halcyon-token token whoami

# A service token for a website, with the scopes it needs and no more, and a year to live:
halcyon-admin token create --label website --scope users:read --scope users:write --expires-at 2027-11-17 --token-out /etc/website/halcyon-token
```

Every command that issues a token (`login`, `token create`, `region token`) prints it **once**, bare, on standard output (details such as its identifier, scopes and
expiry go to standard error); on a terminal it adds a hint to use `--token-out`, since a token printed there stays in the screen's scrollback; the token the server sends back is checked to have the shape of a token (16 to 256 letters, digits, `-` and `_`) before it is printed or written, so a broken or hostile server cannot put anything else on your terminal; with `--token-out FILE` it goes to the file instead and appears nowhere else (`--force` replaces an existing file; without it an existing file is
refused before anything is sent). With `--output json` the whole answer is on standard output, the token included (or `"[written to the file given to --token-out]"` when it went to a file).

## `grid init`

```sh
halcyon-admin grid init --database-host db.example.org --whip-host whip.example.org --admin-name "Grid Owner" --emit compose --services-database-host db.example.org
halcyon-admin grid init --help          # every option, its environment variable and the secrets' variables
halcyon-admin grid init ... --dry-run   # every step and file, changing nothing (no database connection)
```

It checks everything, writes the secrets, creates the schemas and the limited account, makes the first administrator, writes every process's configuration and, with `--emit`, a Compose project or systemd units, then prints the exact commands to go on with.
Safe to repeat; never overwrites a file that differs without `--force` (the old one is kept as `NAME.bak`) and never rewrites a secret. **No option takes a secret as its value**: the database administrator's password, the first administrator's, the asset server's,
the limited account's, the XMPP administrator's and the shared store's are environment variables (`HALCYON_INIT_*_PASSWORD`), `--NAME-file FILE` (one line) or a prompt without echo. Exit codes: 0 done, 1 a step failed (what was done is kept), 2 the answers
are wrong (nothing was done), 130 interrupted at a prompt. `--emit helm` is refused (the Helm chart is not built). The guide, what each step does, the limited account's privileges and the units' restart rules are in
[setting-up-a-grid.md](setting-up-a-grid.md).

## Output and exit codes

`--output table` (the default) prints a record as `name  value` lines and a list as aligned columns, with the next page's `--offset` when there is one; `--output json` (or
`--json`) prints the server's answer as JSON. Errors go to standard error: `halcyon-admin: <code>: <message> (HTTP <status>)`, or, with `--output json`, the API's own
`{ "error": "<code>", "message": "..." }`. Everything the server sends is cleaned before it reaches a terminal (control characters, escape sequences and the bidirectional
overrides become `?`); JSON output is re-written by a JSON writer, which escapes them.

| Exit code | Meaning |
| --- | --- |
| 0 | Done |
| 1 | An error: the server answered one (`400`, `404`, `409`, `5xx`, ...), could not be reached or did not answer in `--timeout` seconds (default 30), or **a change was made but revoking the account's tokens failed** (below) |
| 2 | The command line is wrong (an unknown command or option, a missing or malformed argument, no token or password to be had, a destructive command without `--yes` and without a terminal): nothing was sent |
| 130 | Interrupted with Ctrl-C at a prompt (a password, a token or a confirmation) or before anything was sent: nothing was sent. **Also `--wait` interrupted: the job it was following is not stopped** (the message names `job cancel`). Interrupted while a request was in flight, the request is aborted and the exit code is 1 with a note that the server may have carried it out |
| 3 | The server refused the token (`401`: unknown, expired or revoked) or the token does not allow the command (`403`); a failed login is `401` too |

**The honest outcome.** A change that ends an account's access (`user passwd`, `block`, `delete`, `access remove`, `access remove-all`) answers with what happened to the
account's tokens, and the table shows it as the server said it: `revocation` is `applied` (revoked in every process), `recorded` (the token store was away; it is recorded and
applied within seconds, and until then the old tokens still work: exit 0, with a note), `failed` (the change **is made** but the tokens were **not** revoked and still
work: exit 1, with the command that revokes them), `no_store` (this process has no token store) or `not_needed` (nothing was removed). `revoked` is true only for `applied`.

**Destructive commands** (`user delete`, `region delete`, `role-template delete`, `access remove-all`, `token revoke-all`, `im revoke`, and `process shutdown` and `process restart`, which stop a whole process) ask `Type yes to go on` at a terminal; in a
script they need `--yes`, and without it exit with 2. (The typed operations add the server-side `confirm` field, `--idempotency-key`, `--wait` and `--all`: [below](#typed-operations). A stop has **both** guards: the `--yes` question here and the server's `confirm`. `--dry-run` exists on the commands whose routes can count what they would do; the commands here have none.) **`--yes` is a safety net against slips, not authorisation**: it stops a mistyped id or an unattended script from running a destructive command by accident, and it grants nothing; the token's scopes and the server's own rules decide what is allowed.

**A log-off does not end browser sessions.** `agent logoff USER` logs the account's viewer off, and a session that the grid pages' sign-in page made stands (it is bound to no viewer login, by design). The command cannot know whether the grid has the sign-in page, so it always says so on standard error after it succeeds (`halcyon-admin: note: ...`, never on standard output, so a script that parses the answer is not affected) and names the command that ends them, `user end-web-sessions USER`. For an account that may be in the wrong hands, run both.

**Retries.** A read (`GET`) and `login` are tried again, at most twice, when the server answers `503` with a `Retry-After` of at most ten seconds (`429` for a read as
well); nothing else is ever repeated, so a write is never sent twice.

## Commands

`halcyon-admin --help` lists them, `halcyon-admin <group> --help` a group's, `halcyon-admin <group> <command> --help` a command's options, the route it calls and the scope
it needs. Ids are the dashed UUIDs the API gives (`user list` shows them); a value that is not what its argument must be is refused before it reaches a URL or a body.

**`USER` is an account's id or its name.** Wherever a command below takes a `USER` (`user show`, `access apply`, `token revoke-all --user`, `region create --owner-id` and the rest of the table), `halcyon-admin user reset-code "Jane Doe"` does what `halcyon-admin user reset-code 123e4567-e89b-12d3-a456-426614174000` does. A value that parses as a dashed UUID is an id, exactly as before, and nothing is looked up. Anything else is a name, which the tool resolves before it builds the request: it calls `GET /v1/users?name=` (the search `user list --name` makes, a page at a time, following `next`) and keeps the account whose name is **exactly** the one given.

- **How a name is compared** is how the grid compares one at login: the text is composed (so a decomposed spelling is the same name), case does not matter, and a name is a first name and a last name. A first name alone is the **single-name account**: `halcyon-admin user show Jane` finds the account `user list` shows as `Jane Resident`. A name of three words, or with a control character in it, is no account's name and costs no request. The grid's database also ignores accents when it matches a name; the tool does not copy that, so `Jose Muller` finds no account named `José Müller` (give the exact spelling, or the id) and a near miss is never acted on.
- **No match** is exit 1 with `No account is named X.`. **More than one** (it should not happen, since a name is unique by its look-alike key) is exit 1 listing each account's name and id, and nothing is sent.
- **The account is said on standard error** as `account: Name (id)`, once for each account; standard output is exactly what the command prints for the id, so a script that parses it is not affected. A destructive command's confirmation names the account the same way (`About to run "user delete Jane Doe (123e4567-e89b-12d3-a456-426614174000)": ...`), and a name that nobody has is refused before a password is asked for.
- **A name needs `users:read`**, because the search is `user list`. A token without it (a service token for one job, say) must use ids; the search answers `403` and the tool says so, with exit 3. The search is the user server's, so with `--url` at a region process or the bridge a name cannot be resolved (`404`, and the tool says to point `--url` at the user server): the commands that go there (`alert agent`, `agent caps`, `nuke --owner-id`, the archive filters, `blacklist`, `im`) take ids only.

| Command | Route | Needs |
| --- | --- | --- |
| `health` | `GET /v1/health` | nothing |
| `capabilities` | `GET /v1/capabilities` | nothing |
| `login --name "First Last" [--code-env VAR \| --code-file FILE]` | `POST /v1/auth/login` | nothing (the account must hold `auth:login`) |
| `logout` | `POST /v1/auth/logout` | a token |
| `token whoami` | `GET /v1/auth/whoami` | a token |
| `token create --label L --scope S ... [--expires-at WHEN]` | `POST /v1/tokens` | `tokens:admin` |
| `token list [--user USER]` | `GET /v1/tokens` | `tokens:admin` |
| `token revoke TOKEN_ID` | `DELETE /v1/tokens/{id}` | `tokens:admin` |
| `token revoke-all --user USER` | `POST /v1/tokens/revoke-all` | `tokens:admin` |
| `user create --first F [--last L] [--email E] [--start-region-x X --start-region-y Y]` | `POST /v1/users` | `users:write` |
| `user list [--name N] [--email E] [--limit N] [--offset N]` | `GET /v1/users` | `users:read` |
| `user show USER` | `GET /v1/users/{id}`: prints the account with its `home`, `partnerId` and `preferences` | `users:read` |
| `user terms USER` | `GET /v1/users/{id}/terms`: the versions of the terms the account accepted, newest first, with when and how (`sign-up`, `login`, `account-page`), then the version in force and whether the account accepted it | `users:read` |
| `user two-factor USER` | `GET /v1/users/{id}/two-factor` (the user server, with `[TwoFactor] enabled`): whether the account has two-factor login (`off`, `pending`, `on`), when it was turned on, how many recovery codes are unused, how many computers are remembered and until when it is locked. Never a key or a code | `users:read` |
| `user reset-two-factor USER` | `DELETE /v1/users/{id}/two-factor`: removes the key, the recovery codes and the remembered computers of an account whose resident lost the authenticator and every recovery code, ends its browser sessions and admin tokens and logs its viewer session off, and prints a `note`: if the password may be known to someone else, set a new password first (`user passwd`), then reset. You must hold every scope the account holds | `users:write` |
| `user reset-all-two-factor` | `POST /v1/users/two-factor/reset-all`: removes the second factor of every account that has one, for the operator who is switching two-factor login off (a user server with the switch off does not start while any account has one): switch `[TwoFactor] enabled` on, run this, switch it off. It asks first (`--yes` skips). Each account's rule applies, as for `reset-two-factor`: an account that holds a scope you lack is skipped and counted. Prints `reset`, `skipped`, `failed`, `sessionsEnded` and a `note` (set a new password first for an account whose password may be known to someone else), never which account; each account's viewer session is logged off | `users:write` |
| `user reset-code USER` | `POST /v1/users/{id}/password-reset-code`: makes a password reset code for a resident who cannot log in and **prints it once** (only a hash is kept; treat the output as a secret). One per account (running it again replaces the code); it ends after `[PasswordReset] code_hours`, a day by default. You must hold every scope the account holds, and an account with an in-world god level is refused. Needs `[PasswordReset] channels` set on the grid | `users:write` |
| `user cancel-reset-code USER` | `DELETE /v1/users/{id}/password-reset-code`: removes the account's code, so that one you gave out can no longer be used; says whether there was one. Works with no `[PasswordReset]` channel configured | `users:write` |
| `user forget-computers USER` | `DELETE /v1/users/{id}/remembered-computers`: forgets the computers the account asked the grid to remember; the second factor stays | `users:write` |
| `user password-stats` | `GET /v1/users/password-stats` | `users:read` |
| `user passwd USER` | `PUT /v1/users/{id}/password` | `users:write` |
| `user rename USER --first NAME [--last NAME] [--allow-reserved-name]` | `PUT /v1/users/{id}/name` (the user server): renames an account; a last name left out makes it a single-name account. A name another account has is refused, as is a look-alike of one or a reserved pattern (one message for both; `--allow-reserved-name` needs `names:override`). The old name stays reserved for the account, so nobody else can take it. Refused while the account is logged in (`agent logoff` first) or deleted; ends no token. Prints `changed`, the names as stored and the full name. See [Changes to an account](admin-api.md#changes-to-an-account) | `users:write` |
| `user email USER --email ADDRESS` | `PUT /v1/users/{id}/email` (the user server): sets an account's email; `--email ""` clears it. Printable ASCII, one `@`, a dotted domain, at most 250 characters; the form of a deleted account's address is refused; two accounts may share one. An account the website blocked by its salt stays blocked; one whose only password is a legacy hash is refused (`password_would_be_lost`) an address that is empty or longer than 32 characters, because it cannot stay blocked without losing the password: unblock it first. Refused for a deleted account; ends no token. Prints `changed`. See [Changes to an account](admin-api.md#changes-to-an-account) | `users:write` |
| `user home USER --region REGION_ID --position X,Y,Z [--look-at X,Y,Z]` | `PUT /v1/users/{id}/home` (the user server): sets an account's home. The grid server is asked for the region by id (`region_not_found` for one it does not know); `X` and `Y` are 0 to 256 and `Z` 0 to 10000 metres; the look-at is optional (default `1,0,0`) and stored normalised. A region may keep the old home for up to five minutes, or while the resident stays in it. Refused for a deleted account; ends no token. Prints `changed`, `regionId`, `position` and `lookAt` as stored | `users:write` |
| `user preferences USER [--im-to-email on\|off] [--listed-in-directory on\|off]` | `PUT /v1/users/{id}/preferences` (the user server): sets whether instant messages go to the account's email and whether it is listed in the directory; give at least one, and one left out keeps its stored value (the in-world default, messages to email on and listing off, when none are stored). A region sees a change at once. Refused for a deleted account; ends no token. Prints `changed` and both preferences | `users:write` |
| `user partner USER --partner ID` | `PUT /v1/users/{id}/partner` (the user server): records a partnership the website says both residents agreed, setting each account's partner to the other in one transaction (the website keeps each resident's consent; the grid keeps the partnership and who recorded it). Two accounts that are partners already print `changed` false; a pair with one row written is completed. Refused with `partner_taken` (naming neither account) when either has another partner, and when either is deleted, missing, or holds a scope the token lacks. A region sees a new partner within five minutes, or once the account leaves the region. Ends no token. Prints `changed` and `partnerId` | `users:write` |
| `user partner-end USER` | `DELETE /v1/users/{id}/partner` (the user server): ends a partnership on the word of one of the two, clearing the account's partner and, when the partner's row points back, the partner's too. An account with no partner prints `changed` false. Needs no confirmation: it sets a state. Prints `changed` and `formerPartnerId` | `users:write` |
| `user block USER`, `user unblock USER`, `user delete USER` | `POST .../block`, `POST .../unblock`, `DELETE /v1/users/{id}` | `users:write` |
| `region create --name N --location-x X --location-y Y --internal-port P --external-host H --owner-id USER [...]` | `POST /v1/regions` | `regions:write` |
| `region list [--name N]`, `region show ID`, `region by-port PORT [--host H] [--xml]` | `GET /v1/regions...` | `regions:read` (`by-port` also `region:self`) |
| `region update ID [--field value ...]`, `region delete ID` (`--owner-id` is a `USER`) | `PUT`, `DELETE /v1/regions/{id}` | `regions:write` |
| `region token ID [--expires-in-days N]` | `POST /v1/regions/{id}/tokens` | `tokens:admin` (and `regions:read`) |
| `role-template list`, `role-template show NAME` | `GET /v1/role-templates...` | `access:read` |
| `role-template put NAME --description D --scope S ...`, `role-template delete NAME` | `PUT`, `DELETE /v1/role-templates/{name}` | `access:write` |
| `access show USER`, `access holders SCOPE` | `GET /v1/users/{id}/scopes`, `GET /v1/scopes/{scope}/holders` | `access:read` |
| `access apply USER --template NAME`, `access grant USER SCOPE`, `access remove USER SCOPE`, `access remove-all USER` | `POST .../scopes:apply`, `PUT`/`DELETE .../scopes/{scope}`, `DELETE .../scopes` | `access:write` |
| `im list [--state S]`, `im show AVATAR_ID`, `im revoke AVATAR_ID` | `GET`, `DELETE /v1/im/links...` | `im:read`, `im:write` |
| `process info` | `GET /v1/process` | `diagnostics:read` |
| `process shutdown [--confirm NAME] [--delay-seconds N] [--message T] [--run-id ID]` | `POST /v1/process/shutdown` | `process:control` |
| `process restart [--confirm NAME] [--delay-seconds N] [--message T] [--run-id ID]` | `POST /v1/process/restart` | `process:control` |
| `process cancel-shutdown`, `process cancel-restart` | `DELETE /v1/process/shutdown`, `DELETE /v1/process/restart` | `process:control` |
| `alert process --message T` | `POST /v1/process/alerts` | `announce:write` |
| `alert region REGION_ID --message T`, `alert agent REGION_ID AGENT_ID --message T` | `POST /v1/running-regions/{id}/alerts`, `POST .../agents/{agentId}/alerts` | `announce:write` |
| `running-region list`, `running-region show REGION_ID` | `GET /v1/running-regions...` | `regions:read` |
| `running-region agents REGION_ID` | `GET /v1/running-regions/{id}/agents` | `diagnostics:read` |
| `running-region owners REGION_ID [--min-prims N]` | `GET /v1/running-regions/{id}/owners` | `diagnostics:read` |
| `running-region object REGION_ID OBJECT_UUID` | `GET /v1/running-regions/{id}/objects/{uuid}` | `diagnostics:read` |
| `agent caps REGION_ID AGENT_ID` | `GET /v1/running-regions/{id}/agents/{agentId}/capabilities` | `diagnostics:read` |
| `running-region backup REGION_ID` | `POST /v1/running-regions/{id}/backup` | `regions:control` |
| `running-region stop REGION_ID [--confirm NAME] [--delay-seconds N] [--message T] [--dry-run] [--keep-stopped --definitions-url URL]` | `DELETE /v1/running-regions/{id}` | `regions:control` |
| `running-region debug-show REGION_ID`, `running-region debug REGION_ID [--scripting on\|off] [--collisions on\|off] [--physics on\|off]` (at least one; the lag-storm lever: not stored, asks for no `--yes`) | `GET`, `PUT /v1/running-regions/{id}/debug` | `diagnostics:read`, `regions:control` |
| `running-region wind-show REGION_ID`, `running-region wind REGION_ID [--avg-strength M_PER_S] [--var-strength M_PER_S] [--avg-direction DEGREES] [--var-direction DEGREES] [--rate-change-aloft RATE] [--rate-change-flutter RATE] [--avg-water-strength M_PER_S] [--var-water-strength M_PER_S]` (at least one; the wind and the sea's currents objects feel: not stored, asks for no `--yes`) | `GET`, `PUT /v1/running-regions/{id}/wind` | `diagnostics:read`, `regions:control` |
| `running-region combat-show REGION_ID`, `running-region combat REGION_ID [--entire-region-damage on\|off] [--allow-damage on\|off] [--allow-damage-adjust on\|off] [--restrict-combat-log on\|off] [--restore-health on\|off] [--invulnerability-time SECONDS] [--damage-throttle N] [--health-regen-rate N] [--death-action 0-3] [--damage-limit N] [--damage-adjust-floor N] [--damage-adjust-ceiling N] [--heal-throttle N] [--impact-damage on\|off] [--unset NAME]...` (at least one; the damage and health rules of the region: stored and live at once, asks for no `--yes`; `--unset` names `damageAdjustFloor`, `damageAdjustCeiling` or `healThrottle`) | `GET`, `PUT /v1/running-regions/{id}/combat` | `diagnostics:read`, `regions:control` |
| `running-region start --region-id ID` | `POST /v1/running-regions` | `regions:control` |
| `process logins`, `process set-logins --enabled true\|false` | `GET`, `PUT /v1/process/logins` | `regions:read`, `regions:control` |
| `agent kick REGION_ID AGENT_ID [--message T]`, `agent teleport REGION_ID AGENT_ID --region-name N --x X --y Y --z Z` | `POST .../agents/{agentId}/kick`, `.../teleport` | `sessions:write` |
| `agent logoff USER [--message T]` | `POST /v1/users/{id}/logoff` (the user server) | `sessions:write` |
| `user end-web-sessions USER` | `DELETE /v1/users/{id}/web-sessions` (the user server) | `sessions:write` |
| `blacklist list`, `blacklist add --kind K --value V`, `blacklist remove --kind K --value V` | `GET`, `POST`, `DELETE /v1/process/blacklist` | `diagnostics:read`, `moderation:write` |
| `blacklist clear [--confirm clear]` | `POST /v1/process/blacklist:clear` | `moderation:write` |
| `blacklist purge REGION_ID --kind K --value V [--confirm purge] [--dry-run]` | `POST /v1/running-regions/{id}/blacklist:purge` | `moderation:write` |
| `nuke REGION_ID --owner-id UUID\|all [--confirm TEXT] [--dry-run]` | `POST /v1/running-regions/{id}/nuke` | `moderation:write` |
| `archive list` | `GET /v1/process/content` | `content:read` |
| `archive scan REGION_ID --file NAME` | `POST /v1/running-regions/{id}/archives:scan` | `content:read` |
| `archive load REGION_ID --file NAME [--confirm load] [--dry-run] [--allow-reassign] [--ignore-errors] [--allowed-id UUID ...]` | `POST /v1/running-regions/{id}/archives:load` | `content:write` |
| `archive save REGION_ID --file NAME --store-assets true\|false [--overwrite] [--allowed-creator UUID ...]` | `POST /v1/running-regions/{id}/archives:save` | `content:write` |
| `terrain fill REGION_ID --value M [--confirm fill]`, `terrain revert REGION_ID [--confirm revert]` | `POST /v1/running-regions/{id}/terrain:fill`, `:revert` | `content:write` |
| `terrain elevate REGION_ID --amount M`, `terrain lower ...`, `terrain multiply REGION_ID --factor F`, `terrain flip REGION_ID --direction x\|y`, `terrain rescale REGION_ID --min M --max M`, `terrain bake REGION_ID` | `POST /v1/running-regions/{id}/terrain:elevate`, `:lower`, `:multiply`, `:flip`, `:rescale`, `:bake` | `content:write` |
| `terrain load REGION_ID --file NAME [--confirm load] [--file-width N --file-height N --start-x N --start-y N]`, `terrain save REGION_ID --file NAME [--overwrite]` | `POST /v1/running-regions/{id}/terrain:load`, `:save` | `content:write` |
| `estate list`, `estate show ESTATE_ID` | `GET /v1/estates`, `GET /v1/estates/{id}` (the user server) | `estates:read` |
| `estate put-region ESTATE_ID REGION_ID`, `estate set-owner ESTATE_ID --owner-id USER`, `estate set-managers ESTATE_ID [--manager USER ...]` | `PUT /v1/estates/{id}/regions/{regionId}`, `/owner`, `/managers` (the user server) | `estates:write` |
| `names reserved-list`, `names reserved-add PATTERN`, `names reserved-remove PATTERN_ID` | `GET`, `POST /v1/names/reserved`, `DELETE /v1/names/reserved/{id}` (the user server) | `names:read`, `names:write` |
| `names conflicts --set accounts\|groups\|regions\|estates [--cursor C] [--limit N]`, `names backfill --set accounts\|groups [--cursor C]` | `GET /v1/names/conflicts`, `POST /v1/names/backfill` (the user server) | `names:read`, `names:write` |
| `names lookalikes --name NAME [--cursor C] [--limit N]` | `GET /v1/names/lookalikes` (the user server) | `names:read` |
| `names status` | `GET /v1/names/status` (the user server): counts over the whole sets of the names that hold no key of their own and of the keys that have no owner, and the policy | `names:read` |
| `names orphans --set accounts\|groups [--cursor C] [--limit N]`, `names release SET KEY` | `GET /v1/names/orphans`, `DELETE /v1/names/orphans/{set}/{key}` (the user server): the keys whose owner is gone, and freeing one (only an orphan is ever deleted) | `names:read`, `names:write` |
| `sign-up invite [--uses N \| --unlimited] [--hours N \| --no-expiry] [--label L] [--for-first F [--for-last L]]` | `POST /v1/sign-up/invites` (the user server): makes an invitation code and **prints it, the one time it is shown** | `signup:write` |
| `sign-up invites [--state S] [--created-by USER] [--created-before WHEN] [--cursor C] [--limit N]` | `GET /v1/sign-up/invites` (the user server): the codes by label and count, never a code | `signup:read` |
| `sign-up revoke-invite ID`, `sign-up clear-invite ID` | `DELETE /v1/sign-up/invites/{id}`, `POST /v1/sign-up/invites/{id}/clear` (the user server): stop one code; delete one that has ended | `signup:write` |
| `sign-up applications [--state S] [--cursor C] [--limit N]`, `sign-up application ID` | `GET /v1/sign-up/applications`, `GET /v1/sign-up/applications/{id}` (the user server): the approval queue, oldest first: the name, the state, the times and the note the applicant wrote, cleaned of control characters before it is printed (it is a stranger's text); never a code | `signup:read` |
| `sign-up approve ID`, `sign-up reject ID` | `POST /v1/sign-up/applications/{id}:approve`, `:reject` (the user server): approving turns the application's code into an invitation for that one name and lets the applicant set a password; rejecting keeps the application seven days and then removes it. Both are safe to do twice; `reject` asks before it sends | `signup:write` |
| `sign-up retire-invites --state S [--created-by USER] [--created-before WHEN]`, `sign-up clear-invites --state S [...]` | `POST /v1/sign-up/invites/retire`, `POST /v1/sign-up/invites/clear` (the user server): stop every chosen code that can still be used, or delete every chosen code that can no longer be used; each prints how many (a state is required: `all` is one) | `signup:write` |
| `sign-up reject-applications --state waiting [--applied-before WHEN] [--applied-after WHEN]` | `POST /v1/sign-up/applications/reject` (the user server): rejects every waiting application the filter names (a flood of applications from many addresses is cleared this way) and revokes any invitation an approval of one had made; prints how many were rejected and revoked. The state is required and is `waiting`; it asks before it sends | `signup:write` |
| `grid login`, `grid set-login [--min-level N] [--text T]` | `GET`, `PUT /v1/grid/login` (the user server) | `diagnostics:read`, `grid:write` |
| `grid default-regions`, `grid set-default-regions --location L ...` | `GET`, `PUT /v1/grid/default-regions` (the user server) | `diagnostics:read`, `grid:write` |
| `grid default-logins`, `grid set-default-logins --location L ...` | `GET`, `PUT /v1/grid/default-logins` (the user server) | `diagnostics:read`, `grid:write` |
| `grid sign-up`, `grid set-sign-up --mode M ...` | `GET`, `PUT /v1/grid/sign-up` (the user server) | `diagnostics:read`, `grid:write` |
| `grid terms`, `grid set-terms --terms-version VERSION` | `GET`, `PUT /v1/grid/terms` (the user server): the version of the terms in force and where they are asked (`[Terms] require`), and setting the version for every copy; a new version asks every account again where the terms are asked at login. The version is given with `--terms-version` (`--version` is the program's own); it is 1 to 32 letters, digits, dots, dashes and underscores | `diagnostics:read`, `grid:write` |
| `grid counts` | `GET /v1/grid/counts` (the user server): the agents online, the accounts that are not soft-deleted and the viewer logins of the last day, week and month with the distinct residents of each; the server keeps the answer 60 seconds and `asOf` says when it was read | `grid:read` |
| `grid registration`, `grid set-registration --enabled true\|false` | `GET`, `PUT /v1/grid/registration` (the grid server) | `diagnostics:read`, `grid:write` |
| `job list`, `job show JOB_ID`, `job cancel JOB_ID` | `GET /v1/jobs`, `GET`, `DELETE /v1/jobs/{id}` | `jobs:read` (a cancel also needs the scope that started the job) |
| `events tail [--max-events N] [--last-event-id ID]` | `GET /v1/events` | `jobs:read` |
| `log tail [--max-events N] [--last-event-id ID]` | `GET /v1/diagnostics/log` | `diagnostics:read` |
| `log set-level --level DEBUG\|INFO\|WARN\|ERROR` | `PUT /v1/diagnostics/log-level` | `diagnostics:write` |

### Typed operations

The commands of the typed operations ([admin-api.md](admin-api.md#typed-operations)) act on **the process the address names**: a region process serves `process`, `alert`, `running-region`, `agent`, `job`, `events` and `log`, the user server and the grid server serve `process` (shutdown only), `job`, `events` and `log`. `capabilities` shows which. A running region is `running-region`, never `region` (a definition).

- **`--confirm NAME`** is the server's guard for a stop: the process's name from `process info`. Left out, the server refuses and the error says what it must be (`--confirm must be "simulator-pod-1-9000"`). It is a guard against a slip, not a secret. A stop **also asks `Type yes to go on`** at a terminal, and without a terminal needs `--yes` (exit 2 without it, nothing sent).
- **`--delay-seconds N`** counts down first: the server answers `202` with a job, agents are alerted, and `process cancel-restart` (or `cancel-shutdown`, or `job cancel`) stops it.
- **`--wait`** follows that job: it polls `job show` each second, says each change of state or progress on standard error, prints the finished job, and exits **0 only if the job succeeded** (1 for a failed or cancelled one). A process that stops itself is shown to be gone only by **three refused connections in a row** while its own stop job runs: the tool then says so and exits 0. Any other loss of contact (a timeout: the process may be alive and busy) is exit 1, says that what became of the job is not known, and names `job show`. **Ctrl-C stops the following, not the countdown**: it exits 130 and says the countdown continues and how to cancel it (`halcyon-admin job cancel ID`, or `process cancel-shutdown` / `process cancel-restart`). Following needs `jobs:read` as well as `process:control`.
- **`--idempotency-key KEY`** (8 to 64 letters, digits and `. _ ~ -`) is sent as the `Idempotency-Key` header: a retry with the same key gets the first answer (the same job id) and runs nothing again, and the tool says so on standard error. The tool itself never repeats a write.
- **`--all [--urls URL,URL,...]`** (or `HALCYON_ADMIN_URLS`) does the operation on each address in turn: "every region" is a call to each region process, which is the client's work (one token works on every process that shares the grid's RESP store). Every address is checked before anything is sent, and a stop (`process shutdown`, `process restart`) then **lists the addresses and asks once** (`Type yes to go on`; without a terminal it needs `--yes`, exit 2 without it); each result is under a `== URL` line; an address that fails does not stop the rest, and the exit code is 0 only if all succeeded (3 if any was refused for the token, else 1). **`--confirm all`** takes each process's own name from its `process info`, because you named the addresses; a fixed `--confirm` is one process's name and the others refuse it. With a key, each address also gets its own suffix (`KEY.1`, `KEY.2`): the server keeps a record per process already (the name is part of it), and the suffix keeps the keys apart in a log as well. Only the operations on one process take `--all` (`process`, `alert process`).
- **`log tail`** is `events tail` for the process's log: one line per entry (`time  level  text`; `--json`: one object per line), the last 1000 entries first, then each as it is logged, until `--max-events`, Ctrl-C or the server ends the stream. It is the log only: never a command's output, and the server has already replaced what looks like a secret (a capability path, a token, a connection string, a password hash, an email address) with `[redacted: ...]`. The text of an entry is what a server logged, so it is cleaned like everything the server sends, and a line break inside an entry shows as `?` so that one entry stays one line. Point `--url` at the simulator, the user server or the grid server you mean; each has its own log.
- **`log set-level --level L`** sets the level of the process's console log (the terminal's and the stream's, not the log file's) to `DEBUG`, `INFO`, `WARN` or `ERROR`; `ALL`, `FATAL` and `OFF` are not set through the API.
- **`events tail`** prints each job change as one line (`--json`: one JSON object per line) as it happens, until `--max-events` (default 1000, at most 100000), Ctrl-C or the server ends the stream (a revoked token ends it at its next heartbeat); the first two end with exit 0. `--last-event-id` resumes after an event id. A line over 64 KiB, an event over 256 KiB or an event that is not JSON is a bad answer (exit 1), every character is cleaned as everything the server sends is (with `--json` too: format, bidirectional and control characters in a value become `?`), and the timeout applies to the answer's start, not to the stream.

```sh
halcyon-admin process info                                    # the name, the run id, the regions it hosts
halcyon-admin alert process --message "Restart in 5 minutes"
halcyon-admin process restart --confirm simulator-pod-1-9000 --delay-seconds 300 --message "Restart" --wait
halcyon-admin process cancel-restart                          # changed your mind
halcyon-admin process shutdown --all --urls http://region-a:9701,http://region-b:9701 --confirm all --idempotency-key maint-window-1
halcyon-admin events tail --max-events 50
```

What has no command, on purpose: a console (there is none, ADR 0019 Amendment 3: every operator task has a typed command), a god level (an in-world power and no part of the API, ADR 0036) and account statistics
(there is no such route). A test (`CommandTableTests`) compares this table with the API's OpenAPI document and the route table of [admin-api.md](admin-api.md), so a route
cannot be added without a command.

**Sessions, moderation, region lifecycle and the grid's settings:**

- **A destructive command asks** (`--yes`, or a typed yes at a terminal) **and the server wants `--confirm`**: a region's name for `running-region stop`, the owner's UUID (or `all`) for `nuke`, `purge` for `blacklist purge` and `clear` for `blacklist clear`.
  Left out, the server says what it must be. **`nuke`, `blacklist purge` and `archive load` are the commands that delete or replace content, one region at a time**; `--dry-run` counts what they would delete or replace and does nothing.
- **`running-region stop` deletes nothing**: the region goes offline inside its process (the process stays up), its objects stay in the database, and `running-region start --region-id ID` brings it back (here or in another process: that
  is how a region is moved). **`--keep-stopped --definitions-url URL`** also sets the region's definition to `enabled: false` at the other address once the stop is accepted (the definitions are the user server's), so the region stays offline across a
  restart; a refused stop leaves the definition alone, and a definition that cannot be disabled after an accepted stop is said and exits non-zero. There is no per-region restart command (docs/admin-api.md says why).
- **`grid ...` writes the shared data**: point `--url` at the user server (login, default regions and logins) or the grid server (registration). `--location ""` makes a list empty.
- `--dry-run` is a switch (no value).

**Archives, terrain and estates:**

- **A file is a name in the process's content folder, never a path** (`--file plaza.oar`): `archive list` shows what the administrator has put there, and the tool refuses anything with a separator, a drive letter, a leading or trailing dot, `..` or a space before it
  sends a request (the server's rules are the authority; [admin-api.md](admin-api.md#content-archives-and-terrain)). The administrator puts a file there and collects one by their own means: there is no upload or download command. Point `--url` at the
  region process; one process's folder is not another's.
- **`archive load`, `terrain load`, `terrain fill` and `terrain revert` replace content and ask first** (`--yes`, or a typed yes at a terminal), and the server wants `--confirm load`, `fill` or `revert`. `archive load --dry-run` counts what the archive holds and
  what it would replace. The archive commands start jobs: `--wait` follows one; a cancelled load leaves the region as it was unless it was past its point of no return.
- **`archive save` and `terrain save` never replace a file** unless `--overwrite`; a failed or cancelled save leaves nothing under the name. `--store-assets` is required: true for an archive with the assets in it.
- **Terrain numbers** (`--value`, `--amount`, `--factor`, `--min`, `--max`) are decimal meters, -10000 to 10000; `NaN` and `Infinity` are refused here. The four tile options of `terrain load` go together or not at all.
- **`estate ...`**: point `--url` at the user server. `estate set-managers` replaces the list (`--manager ""` clears it); the answers say whether the accounts' tokens were revoked. `set-owner` and `set-managers` are refused with `estate_region_running` while a region of the estate runs (it would write the old values back): take it offline first. A running region keeps the estate it loaded until it is taken offline and brought online again.

### Examples

```sh
halcyon-admin --url http://127.0.0.1:9701 health
halcyon-admin capabilities

# Accounts. The password comes from a variable, not the command line.
halcyon-admin user create --first Jane --last Doe --email jane@example.org --password-env JANE_PASSWORD
halcyon-admin user list --name "Jane Doe"
halcyon-admin user show 123e4567-e89b-12d3-a456-426614174000
halcyon-admin user show "Jane Doe"                                       # a name in place of the id; the account is said on standard error
halcyon-admin user reset-code "Jane Doe"                                 # prints the code once; "Jane" alone for a single-name account
halcyon-admin user passwd 123e4567-e89b-12d3-a456-426614174000          # asks twice, without echo
halcyon-admin user block 123e4567-e89b-12d3-a456-426614174000
halcyon-admin user unblock 123e4567-e89b-12d3-a456-426614174000
halcyon-admin user delete 123e4567-e89b-12d3-a456-426614174000 --yes

# Access. An account holds scopes; a role template is a list that apply copies onto it.
halcyon-admin role-template list
halcyon-admin access apply 123e4567-e89b-12d3-a456-426614174000 --template observer
halcyon-admin access show 123e4567-e89b-12d3-a456-426614174000
halcyon-admin access grant 123e4567-e89b-12d3-a456-426614174000 regions:write
halcyon-admin access remove 123e4567-e89b-12d3-a456-426614174000 regions:write   # revokes the account's tokens
halcyon-admin access holders users:write
halcyon-admin role-template put regions-editor --description "Edits regions" --scope regions:read --scope regions:write
halcyon-admin role-template delete regions-editor --yes

# Regions: the definition, then the token its process holds.
halcyon-admin region create --name "Welcome Island" --location-x 1000 --location-y 1000 --internal-port 9000 --external-host sim.example.org --owner-id <account id>
halcyon-admin region token <region id> --expires-in-days 90 --token-out region-a.token
halcyon-admin region by-port 9000 --xml --token-file region-a.token       # what the toolkit's loader reads
halcyon-admin region update <region id> --enabled false                    # offline across a restart
halcyon-admin region delete <region id> --yes

# Service tokens.
halcyon-admin token list
halcyon-admin token revoke 0123456789abcdef0123456789abcdef
halcyon-admin token revoke-all --user 123e4567-e89b-12d3-a456-426614174000 --yes
halcyon-admin logout

# The instant-message bridge has its own API address.
halcyon-admin --url http://bridge.internal:9701 im list --state active
halcyon-admin --url http://bridge.internal:9701 im revoke 123e4567-e89b-12d3-a456-426614174000 --yes
```

In a script, branch on the exit code and read the JSON:

```sh
id=$(halcyon-admin user create --first Jane --last Doe --password-env JANE_PASSWORD --json | jq -r .id) || exit
halcyon-admin access apply "$id" --template observer --json
```

## Troubleshooting

| You see | It means |
| --- | --- |
| `connection_failed` (exit 1) | Nothing answered at the address: the process is down, the address or port is wrong, or the API is off (`[AdminApi] enabled`). `capabilities` and `health` need no token and show whether you reached the API |
| `unauthorized` (3) | The token is unknown, expired, or was revoked (a logout, a password change, a removed scope): log in again |
| `invalid_credentials` (3) | The name or password is wrong, or the account does not hold `auth:login`: the API does not say which |
| `forbidden` (3) | The token lacks the scope the command needs (`halcyon-admin <command> --help` names it) or, for access and account changes, a scope the change would grant, remove or take over |
| `not_found` and `HTTP 404` (1) | The process you reached does not serve that group (`capabilities` lists them): the user server serves `user`, `region`, `access` and `role-template`, the bridge only `im` |
| `unavailable` (1) | The process cannot reach its token store or database; a read is retried by itself |
| `halcyon-admin: no token` (2) | None of `--token-file`, `--token`, `HALCYON_ADMIN_TOKEN`, `HALCYON_ADMIN_TOKEN_FILE` is set and there is no terminal to ask at |

## For whoever changes it

The tool is `tools/Halcyon.Admin` (assembly `halcyon-admin`, no package and no reference to any other Halcyon project; a hand-written parser, because System.CommandLine 3.0.0
(stable, maintained) exits 1 on a parse error where this tool's contract is 2 and its table of commands is simpler as data than as builder calls). **A route
family is one more block of `CommandTable.All`** (`CommandTable.cs`): the route, the scope it needs as `docs/admin-api.md` writes it, its arguments (a path value, a query
parameter or a body property, each with the type it is checked as) and the fields a table shows. `CommandTableTests` then holds the block to `/v1/openapi.json` (route,
parameters, body properties and their types, answer fields) and to the docs' route table; a route that should have no command goes in `CommandTable.NoCommand` with its reason.
The typed operations' families are added this way (a `CommandSpec` may say `Idempotent`, `StartsJob`, `Fanout` or `Streams`, which add `--idempotency-key`, `--wait`, `--all` and the stream options; the work is in `AdminCli.Operations.cs`), and its scopes appear in `token create --scope` with no change (a scope is any name the server accepts). `RealApi.Everything()` (in the tests) lists the route groups of every process, the simulator's included, and `CommandTableTests` fails for a group in the code that is not in it. Tests: `tests/Halcyon.Admin.Tests`
(the parser, the help, exit codes, what is sent and printed, the table against the API, the tool against an in-process API and a RESP token store in a container, the built
executable) and `AdminCliTests` in the integration tests (the commands against MySQL).
