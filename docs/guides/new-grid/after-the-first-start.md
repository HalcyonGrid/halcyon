# After the first start

The grid is running. This page checks that it works, then gets it ready for residents. Part of [Setting up a new grid](README.md).

## 1. Log in as the administrator

`halcyon-admin` is how you manage the grid. It talks to the admin API of the user server, which listens on `127.0.0.1:9701` of the grid's machine, so run it there (from the release archive, or the `halcyon-tools` image). Log in as the first administrator you named to `grid init`; it asks for the password:

```sh
halcyon-admin --url http://127.0.0.1:9701 login --name "Grid Owner" --token-out ~/.halcyon-token
halcyon-admin --url http://127.0.0.1:9701 --token-file ~/.halcyon-token token whoami
```

The token is saved in a file only you can read, and lasts twelve hours at most (an hour without use). To avoid repeating `--url` and `--token-file`, set them in your shell:

```sh
export HALCYON_ADMIN_URL=http://127.0.0.1:9701
export HALCYON_ADMIN_TOKEN_FILE=~/.halcyon-token
```

## 2. Log in with a viewer

In your viewer's grid manager (in Firestorm: Preferences, OpenSim, Grid Manager), add the grid by its login address:

- **Without TLS:** `http://<your public address>:8002/`
- **With TLS:** `https://<your grid's name>/login`

`grid init` printed the exact address. Log in as the first administrator. You should arrive in the first region, dressed in the default outfit rather than as a cloud.

## 3. Check the grid

- **Every process is healthy.** With Compose, `docker compose ps` shows each one `healthy`. With systemd or by hand, each process answers `GET /health/ready` on its own port with `{"status":"Healthy"}`.
- **Every region is up:** each one shows on the viewer's world map, and each region process answers `/health/ready`.
- **Building works:** rez a box, change it, take it back into inventory.
- **Assets work:** upload a texture and put it on the box. If textures stay grey, check that Aperture is running and can reach WHIP.
- **Scripts work:** put a new script in the box; it should say "Script running" in local chat.
- **Messages work:** make a second account (next step), send it an instant message while it is logged out, and log in as it to see the message arrive.

## 4. Make accounts

```sh
export NEW_PASSWORD='...'
halcyon-admin user create --first Jane --last Doe --email jane@example.org --password-env NEW_PASSWORD
```

A last name is optional: `--first Jane` alone makes a single-name account. New accounts get the starting inventory and the default outfit. Names may use any script and emoji, but a name that looks like an existing one is refused, and so are reserved names such as `admin` and `support`; `halcyon-admin names reserved-list` shows the reserved patterns.

**Giving someone access to the admin API** is done with role templates, which copy a list of permissions onto an account:

```sh
halcyon-admin role-template list
halcyon-admin access apply <account id> --template observer        # read-only
halcyon-admin access apply <account id> --template administrator   # everything
```

Editing a template later changes no one who already has it. [admin-api.md](../../admin-api.md) explains each permission.

## 5. Make the grid yours

- **The grid pages** (splash, terms of service, about, help, destinations, status) have built-in text. Put your own `splash.html`, `terms.html`, `about.html`, `help.html` and `destinations.json` in the grid pages' configuration directory, in a `pages` folder (`config/gridpages/pages/` in the `grid init` output), and restart the grid pages. **Write your own terms of service**: the built-in page says it is not legal text. [grid-pages.md](../../grid-pages.md)
- **Region names, positions and owners** are in each region's `Regions/region.toml`. `grid init` named them `<grid nick> Region 1`, `<grid nick> Region 2` and so on (or after `--region-name-prefix`), owned by the first administrator. Edit and restart the region, or move the definitions into the admin API with the `region create` and `region token` commands `grid init` printed.
- **The login message, who may log in, and the default regions** are grid settings you can change while the grid runs: [admin-operations.md](../../admin-operations.md).
- **Every other setting** is in [configuration.md](../../configuration.md). Change a process's file in its configuration directory and restart that process.

## 6. Back up

A grid is four things, and each needs its own backups, kept off the machine:

| What | Where | How |
| --- | --- | --- |
| The databases | MySQL | `mysqldump` of both schemas on a schedule ([MySQL](mysql.md#backups)) |
| The assets | WHIP's `disk_storage_root` | A copy of the folder ([WHIP](whip.md#backups)) |
| The regions' data | Each region's data directory (the `region-*-data` volumes with Compose) | A copy; it holds the scripts' saved states and compiled programs |
| The secrets and configuration | The `grid init` output directory | A copy, kept as private as the secrets themselves |

The shared store needs a backup only to save everyone logging in again after a loss ([shared store](shared-store.md#if-the-store-is-lost)).

## 7. Keep it up to date

Watch the [releases page](https://github.com/HalcyonGrid/halcyon/releases). Each release has notes in [docs/release-notes/](../../release-notes/), and [upgrading.md](../../upgrading.md#what-a-version-number-promises) says what each kind of release asks of you: a patch is a restart onto the new programs; a minor release upgrades the databases first and can be done while the grid runs; a major release stops the grid.
