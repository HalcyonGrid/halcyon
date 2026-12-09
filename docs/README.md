# Halcyon documentation

An index of the documents in this folder, by who is reading. The [README](../README.md) says what Halcyon is; [CONTRIBUTING.md](../CONTRIBUTING.md) is the developer's way in.

## Grid operators

| Document | What it is |
| --- | --- |
| [guides/](guides/README.md) | **Start here.** Step-by-step guides: upgrading from 0.9.45 (with moving MySQL 5.6 to 8.4), and setting up a new grid with each supported option |
| [release-notes/10.0.2.md](release-notes/10.0.2.md) | The current release, a patch of 10.0: what it fixes |
| [release-notes/10.0.1.md](release-notes/10.0.1.md) | A patch of 10.0: what it fixed |
| [release-notes/10.0.0.md](release-notes/10.0.0.md) | What is in 10.0, what changed from 0.9.45, and what is known not to work |
| [setting-up-a-grid.md](setting-up-a-grid.md) | The reference of `halcyon-admin grid init`: every answer, what it writes and why |
| [upgrading.md](upgrading.md) | What a version number promises, and the steps from each release to the next |
| [configuration.md](configuration.md) | Every setting |
| [configuration-migration.md](configuration-migration.md) | Moving from `.ini` files to TOML |
| [database.md](database.md) | Creating and upgrading the databases with `hc-database` |
| [containers.md](containers.md) | The container images, the health endpoints, and what a process writes |
| [scaling.md](scaling.md) | Where each process stands on running several copies |
| [admin-api.md](admin-api.md), [admin-cli.md](admin-cli.md), [admin-operations.md](admin-operations.md) | The `/v1` admin API, its command-line client, and every operator task |
| [metrics.md](metrics.md) | The metrics every process exports |
| [security.md](security.md) | Password storage, the login and TLS |
| [grid-pages.md](grid-pages.md) | The splash, terms, about, help, destinations, status and sign-up pages |
| [getting-in.md](getting-in.md) | How residents get an account: sign-up, the account service channel, and the switches that turn each on |
| [map-change-notices.md](map-change-notices.md) | What a region tells a map tile service when it changes |
| [compatibility.md](compatibility.md) | What a website toolkit and other operator tooling depend on |
| [asset-provenance.md](asset-provenance.md) | Where every binary asset Halcyon ships comes from |
| [issue-triage.md](issue-triage.md) | The open issues and pull requests, sorted |

## Residents' features, as the grid provides them

| Document | What it is |
| --- | --- |
| [viewer-support.md](viewer-support.md) | Which viewers Halcyon targets and what they need |
| [environment.md](environment.md) | Sky, water and day cycles (EEP) |
| [pbr-materials.md](pbr-materials.md), [bakes-on-mesh.md](bakes-on-mesh.md), [animated-mesh.md](animated-mesh.md) | The newer content formats |
| [groups.md](groups.md), [invitations.md](invitations.md) | Groups, friendship offers and group invitations |
| [display-names.md](display-names.md), [profiles.md](profiles.md), [unicode.md](unicode.md) | Names, profiles and full Unicode |
| [estate-capabilities.md](estate-capabilities.md) | Estate and region settings in the viewer |
| [starter-outfit.md](starter-outfit.md) | The default outfit new accounts wear |
| [crossings.md](crossings.md) | Region crossings, and what a script keeps across one |
| [offline-messages/](offline-messages/api.md) | Offline instant messages |

## Scripters

| Document | What it is |
| --- | --- |
| [lsl-coverage.md](lsl-coverage.md) | Every Second Life LSL name and its state in Halcyon |
| [release-notes/10.0.0.md](release-notes/10.0.0.md#lsl) | What 10.0 brings for scripts |
| [lsl-json.md](lsl-json.md), [lsl-string-codec.md](lsl-string-codec.md) | The JSON functions and the string codec |
| [bot-lsl-functions/](bot-lsl-functions/) | The bot functions, with examples |
| [script-editor-syntax.md](script-editor-syntax.md) | The syntax file a script editor uses |
| [physics-validation.md](physics-validation.md) | What to expect of the physics, and what to check in a viewer |

## Developers

| Document | What it is |
| --- | --- |
| [architecture.md](architecture.md) | The processes and how they talk |
| [developing.md](developing.md) | Running a grid while you work |
| [releasing.md](releasing.md) | The release runbook: patch against minor, the branches, the version, tags and what CD publishes |
| [adr/](adr/README.md) | Architecture decision records (and `<project>/adr/` for each project's own) |
| [service-host.md](service-host.md) | Building a grid-side service |
| [aperture/](aperture/README.md), [inventory/](inventory/api.md), [offline-messages/](offline-messages/api.md) | The protocols of the grid services |
| [phlox/](phlox/architecture.md) | The LSL compiler and virtual machine |
| [chattel/](chattel/releasing.md) | The asset library: modernization notes and release runbook |
| [viewer-validation.md](viewer-validation.md), [wire-comparison.md](wire-comparison.md) | Checking behaviour against a real viewer |
| [legacy-viewer-paths.md](legacy-viewer-paths.md) | Which old viewer paths are retired and why |
| [legacy-comparison.md](legacy-comparison.md) | Halcyon 10 measured against v0.9.45: crossings, physics, scripts |
| [grid-features.md](grid-features.md) | The audit of which grid features Halcyon provides itself |
