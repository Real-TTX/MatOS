# The app catalog

An app in the store is a normal **`docker compose` file** with one extra top-level block, `x-matos`. Compose ignores
`x-*` keys, so the same file also runs with plain `docker compose up`.

Built-in entries live in [`src/MatOS.Core/Catalog/apps`](../src/MatOS.Core/Catalog/apps) and are embedded in the
image. Your own entries go to **`/data/catalog/*.yml`** (the data volume); use **Settings → Store → Read the catalog again** to pick them up.
A file with the same `id` as a built-in entry **replaces** it, and a file that cannot be parsed is skipped and logged.
Entries can also come from a **Git repository** added as an app source in *Settings → Store* (see "App sources" below).
The apps of the **App Builder** are a third source, `/data/builder/catalog/made-<slug>.yml`, written by MatOS (docs/ARCHITECTURE.md "The App Builder"): their entries
are marked `madeHere: true` and their ids start with `made-`; an entry so marked anywhere else, or one without the mark in that folder, is skipped. The store does not
list them: they are installed and changed from the builder.

## Example

```yaml
x-matos:
  id: wiki                    # lowercase letters, digits, dashes; the folder and project name derive from it
  name: Wiki
  tagline: Notes for the family
  description: A longer text for the install page.
  category: Productivity      # groups the store
  role: app                   # app | proxy | ddns | docker | identity | mail | ai  (the role of an engine: Matcad, Matddns, MatDock, MatIdentity, MatSMTP, MatAi)
  icon: wiki.svg              # a file below wwwroot/img/apps/, an https URL, or leave out for a generated tile
  homepage: https://example.com/wiki
  screenshots:                # optional: the pictures of its page in the store (a file below wwwroot/img/store, or an https URL in an entry of your own)
    - src: wiki/home.webp
      caption: The start page   # what it shows, in a few words: its alt text and the line under it
  recommended: false          # offered first in the store (infrastructure roles only)
  core: false                 # true for the six engines: installed by the wizard, cannot be uninstalled
  state: beta                 # integrated | beta | alpha | preview | third-party: how far the app is along in MatOS (see "App states")
  stateNote: Not yet tested end to end through MatOS.   # optional, one sentence: what is missing for the next state
  signInNote: You sign in with your MatOS account.     # optional, one sentence: what the one sign-in means when the app asks for a password of its own afterwards
  ui:
    service: wiki             # the compose service with the web UI
    port: 3000                # its port inside the container
    hostPort: 3000            # tried first on the host; a free port from the pool is used when taken
    path: /login              # optional: appended when the app is opened
    signIn: /Account/Login    # optional: where its sign-in starts; with MatIdentity the app is opened here, so the person lands in it without a click
    https: false              # optional: true when the app works only over HTTPS; without a domain the store and its page say so ("Apps of other makers")
  shared: [proxy]             # more services that must be reachable by the reverse proxy and the other apps (the UI service always is); they join the networks the app is on
  routes:                     # only for the reverse proxy (a provider of web.route): the service that listens for the routes;
    service: caddy            # without a domain MatOS publishes the port of every app here (the apps publish none)
  provision: matcad           # optional: a built-in provisioner to run after the install (matdock | matcad | matddns | matidentity | matsmtp)
  platform: true              # optional: the app speaks the platform contract (MatDesign docs/PLATFORM.md): MatOS gives it MAT_API_KEY and a Manage page
  consumes:                   # optional: what the app uses of other apps (MatDesign docs/PLATFORM.md "Capabilities"); the broker binds each when a provider is installed
    - capability: identity.oidc   # the sign-in through MatIdentity (params: callback /signin-oidc, signedOut /signout-callback-oidc, backchannel /signout-backchannel)
    - capability: mail.smtp       # its mail through MatSMTP (params: sender = the part before the @, default the slug)
    - capability: notify          # its notifications through MatOS (MATOS_NOTIFY_URL, MATOS_NOTIFY_TOKEN); MatOS is the provider
  notes:
    - Shown as a hint on the install page.
  variables:
    - key: ADMIN_PASSWORD
      label: Admin password
      type: secret            # text | secret | number
      generate: true          # an empty answer becomes a random password
      help: Leave empty to generate one.
    - key: DB_PASSWORD
      type: secret
      generate: true
      hidden: true            # not asked: always generated
    - key: TIMEZONE
      default: Europe/Berlin
      advanced: true          # below "Advanced" in the form
  folders:                    # optional: data folders the person may put on a volume of their own (see "Data folders")
    - volume: wiki-files      # a named volume of the compose file (top-level volumes) that a service mounts
      name: Attachments       # what it holds, in a few words
      purpose: The files people attach to pages.   # optional, one sentence: the hint of the choice
      readOnly: false         # true: the app only reads it, a chosen volume is mounted read-only
  credentials:                # the "Initial credentials" card of the app (admins only)
    - label: Username
      value: admin
    - label: Password
      value: ${ADMIN_PASSWORD}
      secret: true            # hidden until the admin asks to see it

services:
  wiki:
    image: ghcr.io/example/wiki:latest
    restart: unless-stopped
    environment:
      ADMIN_PASSWORD: ${ADMIN_PASSWORD}
      TZ: ${TIMEZONE:-UTC}
    volumes:
      - wiki-data:/data
      - wiki-files:/data/files

volumes:
  wiki-data:
  wiki-files:
```

## Rules

- **Do not publish the UI port in the compose file.** MatOS publishes it itself (`ui.port` on a free host port) in the
  rendered compose file. Ports that are fixed on purpose (80/443 of a proxy, the mail ports of MatMail, git over SSH of MatGit) are written in the
  compose file; MatOS checks them before the install: a port a variable names (MatSMTP's `SUBMISSION_PORT`, MatGit's `SSH_PORT`) gets the next free port when
  another container holds it and the install log says so, a port written as a number stays, with a warning. They stay when Matcad routes the app (it routes only the UI port).
  An app that names such a port in its pages gets the same variable, so a moved port reaches it too (MatGit: `Ssh__PublicPort: ${SSH_PORT:-7022}`).
- **Named volumes only.** A relative bind mount would resolve inside the MatOS container.
- **Answers reach compose as `${KEY}`** from the app's `.env`. Besides your variables you can use `${MV_SLUG}`,
  `${MV_PROJECT}`, `${MV_PUBLIC_HOST}` and `${TZ}`. Values must not contain a single quote or a line break.
- Every `${KEY}` in the compose file needs a variable or a default (`${KEY:-default}`); the unit tests check this for the
  built-in entries.
- A catalog entry with `provision: matcad` (or `matddns`, `matdock`, `matidentity`, `matsmtp`) connects the engine after the install; other provisioners are C# classes
  implementing `IAppProvisioner`. An engine also needs its API key as a generated, hidden variable (`MATCAD_API_KEY`, `MATDDNS_API_KEY`,
  `MATDOCK_API_KEY`, `MATSMTP_API_KEY`; MatIdentity uses `MAT_API_KEY`) that the compose file passes to the container the way the engine expects it (see [ENGINES.md](ENGINES.md)).
  The six engines are `core: true` (the wizard installs them, the app list cannot remove them); `EngineIds.All` names them in the order they are installed. MatAi
  has no provisioner and no key of its own for MatOS: MatOS reaches it through the platform contract (`platform: true`, `MAT_API_KEY`) like any app.

## Data folders

Some apps keep files the person wants elsewhere: the photos of a photo app on the NAS, the documents of a file app on a bigger disk. **Every** named volume of the
compose file that a service mounts (not an `external` one) is a data folder that the store page (*Before you install*, *Where it keeps its data*) and the app's page *Data folders* offer to put on a
**volume of MatOS** (made under *Volumes*: on this machine, a folder of this machine, an SMB share or an NFS share), on a volume an app of MatOS left behind, or on a new share or folder made right there
(docs/ARCHITECTURE.md "Volumes and the file explorer"). Without `folders` MatOS names such a volume after its key (`db-data` is *Db data*) and guesses what it holds from where it is mounted
(*The database of db.*); `folders` gives it the words of the entry (an engine, `core: true`, offers only the folders it names):

- `volume`: a key of the top-level `volumes` of the compose file, mounted by at least one service (short `wiki-files:/path` or long `{type: volume, source, target}`);
  not an `external` one. The parser reads where it is mounted (shown as the hint) and refuses a folder that names no such volume, has no `name` or is named twice.
- `name` and `purpose`: what the store page (*Storage*) and the app's page *Data folders* show; `readOnly: true` for an app that only reads the folder (a chosen
  volume is mounted read-only: `:ro`, or `read_only: true` in the long form).
- **Without a choice nothing changes**: the volume stays the app's own, as compose makes it. With one, MatOS renders it as `external: true` with the name of the chosen
  volume; the rest of the entry stays as it is. The choice is kept as the variable `MATOS_FOLDER_<VOLUME>` (upper case, other characters `_`; empty = its own volume),
  which the entry neither declares nor uses.
- Keep the folder a volume of its own (not the data volume of the app with its database), so a share holds only what belongs there. MatDock leaves a network share out of
  the app's backups.
- In use: **MatPhoto** (`matphoto-photos` at `/storage/photos`, the *Photo library*, which MatPhoto reads as a local storage).
- A volume chosen that is a **network share** is mounted with `nocopy`: Docker does not copy the files of the image onto it (it cannot keep their times and owners
  there). **Further folders** the person adds (a volume at a path of a service, `MATOS_MOUNTS`) are not part of the entry either: MatOS adds them to the compose file.

## Choices for the home screen

An app of the platform contract may put several launchers on the home screen (its `/api`, `contributes.launchers`): Matgate puts Matgate itself and its quick connect
apps there. `home.extras` makes a group of them a **choice of the install** (owner, 2026-12-04: *"the icons as an install option"*):

```yaml
x-matos:
  platform: true
  home:
    extras:
      - id: quick-connect                  # lowercase letters, digits and dashes, once
        label: Quick connect apps          # the words of the checkbox
        text: Terminal (a shell of this machine), SSH, Remote Desktop and VNC as apps of their own.
        launchers: [terminal, ssh, rdp, vnc]   # ids of the app's launchers
        default: true                      # ticked unless the person says otherwise
```

- The store page shows each as a checkbox under *Before you install*, *On the home screen*; the app's page has the card *On the home screen* to change it later
  (nothing is deployed again: only MatOS reads it).
- The choice is the hidden variable `MATOS_HOME_<ID>` (`MATOS_HOME_QUICK_CONNECT`, `true`/`false`), which the entry neither declares nor uses (`HomeExtras`). An app
  installed before the entry had the choice has the `default`.
- A launcher left out **starts off the screen** (`IndexModel.ArrangeAsync`, `offScreen`): it waits in *All apps*, where the person can still drag it onto a page. One the
  person already placed stays where it is.
- The parser refuses an extra without `platform: true`, without a label or a launcher, or with an id twice.

## The store

The plain first look of the store is an app store: the **app of the day** (one app of *Made for MatOS* with a picture, another one each day), the row **Made for MatOS**
(every `app` that is integrated or a beta and consumes `identity.oidc`) and a **shelf per category** (`category`; *System* last) with *See all*. A card shows the icon,
the `tagline`, the state when it is not yet a beta, and marks for `identity.oidc` (the one sign-in) and `mail.smtp` (mail through MatOS). The page of an app shows the
`screenshots` in a row that scrolls sideways, the `description`, what the app gets from MatOS, its facts and more apps of its category.

Pictures of a built-in entry are WebP files, at most 1280 px wide, in `src/MatOS.Web/wwwroot/img/store/<id>/` (taken from `docs/images` of the app's repository);
`CatalogTests` checks that every icon and picture is there and that every Mat app has one to six. Categories in use: Productivity, Files, Media, Communication,
Business, Finance, Developer, Fun, Monitoring, Tools, Websites, System.

## App sources

A Git repository of entries, yours or someone else's, added in **Settings → Store → Add a source** (docs/ARCHITECTURE.md "App sources"): its https address, a branch
(empty: the default one), the folder of the entries (empty: the root) and, for a private repository, an access token. MatOS fetches it when it is added, on *Fetch now*
and once a day; its apps show in the store with the name of the source as a pill. GitHub, GitLab, Bitbucket, Gitea, Forgejo and Codeberg work (MatOS reads the
branch through git's HTTP protocol and downloads the host's archive of that commit).

**One app**: a `matos.yml` in the folder. **Many apps**: `*.yml` entries in the folder (a YAML file without an `x-matos` block, such as a workflow, is not an entry),
or one folder per app with its `matos.yml`, one level down. The icon (`icon`) and the pictures (`screenshots[].src`) are files of the repository **relative to the
entry** (`../shared/logo.svg` works as long as it stays in the repository; svg, png, webp, jpg, gif), or https addresses. Only these files and the entries are kept of
a fetch. A minimal repository:

```
my-apps/                     # https://github.com/me/my-apps, folder: apps
  README.md
  apps/
    wiki/
      matos.yml              # x-matos: { id: wiki, name: Wiki, icon: icon.svg, screenshots: [{ src: home.webp, caption: The start page }], ui: ... }
      icon.svg
      home.webp
    notes.yml                # x-matos: { id: notes, name: Notes, icon: ../icons/notes.png, ... }
  icons/
    notes.png
```

The rules of a source:

- **Its apps are `third-party`**, whatever their `state` says (only the official store keeps the states of its entries).
- **It never replaces an entry before it**: an id of the built-in catalog, of an engine, of your own files or of a source added earlier stays as it is, and the source
  lists the conflict. Change the id of the entry, or put a copy into `/data/catalog` to replace a built-in app on purpose.
- **It offers apps only**: `core: true`, the role of an engine (`proxy`, `ddns`, `docker`, `identity`, `mail`, `ai`), a `provision`, `madeHere` and ids starting with `made-`
  are refused.
- **An entry can be 512 KB, the entries of a source 4 MB together** (more than a thousand ordinary ones). They are read in the order of their names, first the files of the
  folder, then the folders; from the first one over the 4 MB on, none is offered, and the source says so.
- An entry that cannot be parsed, a picture that is not there and every refusal are listed on the page of the source with the file and why; the other entries are offered.
- An app installed from a source keeps it (its page names it) and gets the changes of its entry with the next fetch. Adding a source says it plainly: its apps run with
  access to this computer's Docker, so add only repositories whose makers you trust.

## App states

Every app has a `state`; the store shows it as a pill and filters by it, and the README lists every built-in app with it (`AppStateTests` keeps the table in step
with the catalog: run the tests with `MATOS_WRITE_README=1` after a change). The values are `AppStates` in `CatalogModels.cs`:

| State | Meaning |
|---|---|
| `integrated` | fully part of MatOS and tested through it (the engines, an app that uses all of them) |
| `beta` | uses the engines (the one sign-in, ...), not yet tested end to end through MatOS |
| `alpha` | installs and runs, its integration is not released yet: the install page warns |
| `preview` | announced only (its image is not published): the store does not install it |
| `third-party` | not a Mat app: it runs as its maker built it; where it can, the entry connects it to the one sign-in and the mail (see "Apps of other makers") |

Every built-in entry names its state (a unit test checks); an entry in `/data/catalog` (or of Mattiverse) without one is `beta`; an app of a source is `third-party` ("App sources"). An unknown state is an error of the entry.
`stateNote` is one sentence on one line: what is missing for the next state (for an integrated app, what it does).

## The platform contract and what an app uses

- `platform: true` adds the hidden, generated variable `MAT_API_KEY`; the compose file passes it as `MAT_API_KEY: ${MAT_API_KEY}`. The app gets a tab **Manage**, drawn from its `/api`.
- `consumes` lists the capabilities the app uses (`capability`, `version` (default 1), `params`): `identity.oidc` for the sign-in through MatIdentity, `mail.smtp` for its mail
  through MatSMTP, or any other (MatDesign docs/PLATFORM.md "Capabilities"). The broker binds each to an installed provider and passes the binding's variables
  (`MATIDENTITY_*`, `MATSMTP_*`, ...) to the app's web service and its `.env`; without a provider they are empty and the app does it itself. An app whose image says what it
  consumes in its own `/api` needs no entry (what the `/api` says is added; it wins for the same capability). `identity.oidc` needs a `ui`.
  A capability another app provides works the same way: MatCMS (no `/api`) consumes `cms.cloud` in its entry, MatCMS Cloud (`platform: true`) provides it in its `/api`,
  and the broker binds every MatCMS to the cloud (`MAT_CMS_CLOUD_URL`, `_INTERNAL_URL`, `_KEY`, a key capability: docs/INTEGRATION.md "MatCMS Cloud"). The provider must be
  `platform: true` (the broker reads what it provides from its `/api` and binds with its `MAT_API_KEY`); the consumer need not.
- `notify` hands the app's notifications to MatOS (MatDesign docs/PLATFORM.md "`notify`", docs/ARCHITECTURE.md "Notifications"). MatOS itself is the provider, so it
  works without any other app: the app gets `MATOS_NOTIFY_URL` and `MATOS_NOTIFY_TOKEN` (pass them as `MATOS_NOTIFY_URL: ${MATOS_NOTIFY_URL:-}` in a service other than the
  web service) and posts `{title, text, severity, link, key, audience, to}` with the token as bearer. No parameters. An image that says it in its `/api` needs no entry.
- The old keys `identity: {}` (with `callback`, `signedOut`, `backchannel`) and `mail: {}` (with `sender`) are read as `identity.oidc` and `mail.smtp` with those parameters, so a
  catalog copy of an earlier MatOS (or of Mattiverse) keeps working. The variables an earlier MatOS filled for them are taken over as the app's bindings at its next deploy.
- A service other than the web service that needs the variables (the one that sends the mail) names them in the compose file (`MATSMTP_HOST: ${MATSMTP_HOST:-}`): the values are in the
  `.env`. List it in `shared` too, so it reaches the provider. The web service gets them by itself.

## Apps of other makers

A well-known app (Nextcloud, Vaultwarden, Paperless-ngx, ...) is an entry like any other, with `state: third-party`, its official image (the major tag where the
maker publishes one, else the line its own compose file follows), named volumes and its database as a service of the stack. It reads its settings under its own names,
so the entry translates; no code of MatOS knows the app:

- **The sign-in and the mail.** The entry `consumes` `identity.oidc` with the paths of the app (`callback`, `signedOut`; `backchannel: ""` when the app takes no
  back-channel logout) and `mail.smtp` with its `sender`, and passes `MATIDENTITY_*` and `MATSMTP_*` to the service. Its **start** (`entrypoint: [/bin/sh, -c, ...]`
  that ends with `exec` of the image's own entrypoint) sets the app's names only while a binding is there: an empty setting would stop most apps
  (`if [ -n "$$MATIDENTITY_CLIENT_ID" ]; then export SSO_ENABLED=true ...; fi`). `$$` is a `$` for the shell; a single `$` is filled by compose from the `.env`.
- **Its public address.** `MAT_PUBLIC_URL` (the route under the domain, or this host by the address of the settings) reaches an app outside the contract only when its
  compose file names `${MAT_PUBLIC_URL:-}`: Vaultwarden's `DOMAIN`, Paperless's `PAPERLESS_URL`, Nextcloud's trusted domain. Empty while MatOS does not know a real address.
- **Settings only a command sets** (Nextcloud's `occ`): a script as a top-level `configs:` entry with `content:` (compose writes it), mounted into the service and run by
  the app's own hook at every start, so it follows the bindings.
- **What a sign-in of another maker needs**: the apps ask MatIdentity at its public address, server to server (they know no internal address). That address has to be
  reachable from the containers: a domain whose name resolves to this machine from inside, or the address of this machine in the settings (not `localhost`). A container
  does not know the name of this machine (`pc-terminal`, `server.local`: only the LAN's resolver or mDNS knows it), so MatOS gives every service that name as
  `extra_hosts: <name>:host-gateway` ("What MatOS adds"); an IP address needs nothing. MatIdentity asks every app for PKCE; the entries switch it on where the app has a
  setting for it.
- **An app that works only over HTTPS** (Vaultwarden: Bitwarden's web vault, browser extensions and apps refuse a server on plain HTTP, also on `localhost`) says so with
  `ui.https: true`. Without a domain MatOS serves an app at this machine and its port over HTTP: the store and the page of the app then warn (`AppAddresses.HttpsMissing`),
  and while MatOS itself is opened over plain HTTP it opens in a new tab rather than the window (a frame is a secure context only when the page around it is one:
  `FramePolicy.SecurePageMissing`).
- **What the one sign-in means** for an app that still asks for a password of its own afterwards (Vaultwarden's master password): `signInNote`, one sentence the store
  shows instead of "No new password to remember".
- **The window**: an app that sets its own `frame-ancestors` from a setting gets MatOS's addresses when its compose file names `${MAT_FRAME_ANCESTORS:-}` (Vaultwarden's
  `ALLOWED_IFRAME_ANCESTORS`); its route then carries no frame headers of MatOS.

- **A first start that takes long** (Nextcloud installs itself for a minute or two): MatOS deploys the stack again a few seconds after the install, once the
  bindings are there, and that recreates the web service. `stop_grace_period` long enough for the first start lets it finish (the start script runs as process 1,
  which ignores the stop signal until the app's own server takes over).
- **What the test showed** (a second MatOS, 2026-11-27): MatIdentity names its issuer with a slash at the end, and before its dev of 2026-11-27 (0747e53) the binding's
  `MATIDENTITY_AUTHORITY` came without it, so an app that compares the two (Vaultwarden) gets `${MATIDENTITY_AUTHORITY%/}/` (right with either); Vaultwarden lets in only a person whose e-mail is confirmed in MatIdentity; Nextcloud's
  user_oidc and the Bitwarden web vault need https; Home Assistant (2026.8 and later) keeps its proxy settings in `.storage/http`, and undoes a change no administrator
  confirms, so its entry writes that store on the first start.
- **What the test of Vaultwarden showed** (the dev stack, 2026-12-01; docs/INTEGRATION.md "Vaultwarden"): without `offline_access` MatIdentity gives no refresh token, and
  an app that ties its session to the provider's tokens (Vaultwarden) signs the person out with the access token (30 minutes): ask for it where the app takes a list of scopes.

An app whose sign-in can only be set in its own administration or in a file that locks every other setting (Immich) is not connected; its note says how to do it by hand.

## Bindings and contributions (contract 2)

An entry says nothing about what the app provides, consumes or adds to the home screen: the app says it itself in its `/api` (MatDesign docs/PLATFORM.md "Capabilities",
"Bindings", "Contributions"), and the broker (`BindingBroker`) reads it after the install. For an entry with `platform: true` the broker adds, to the UI service and the `.env`:

- the variables of its bindings (`MAT_OFFICE_EDIT_URL`, `_INTERNAL_URL`, `_KEY` for an app that consumes `office.edit`, ...), passed as `NAME: ${NAME:-}`;
- `MAT_INTERNAL_URL` (where the other apps reach it on the shared network) and `MAT_PUBLIC_URL` (only when it is a real address: a route under the domain, or this host by the
  address of the settings).

Do not list these in the compose file: the entry stays the same whatever is installed beside the app. A variable the entry declares itself wins over the broker's.

## For the apps of the nodes

A provider whose binding names one of its containers (an SMTP host on the shared network: MatSMTP's `MATSMTP_HOST`) cannot be reached from an app on another node
(docs/ARCHITECTURE.md "Nodes"). Its entry may publish that port on this machine for them: `nodeListen` names a variable of the entry that says on which address of this
machine the compose file publishes the port, the loopback by default:

```yaml
x-matos:
  nodeListen: NODE_LISTEN
  variables:
    - key: NODE_LISTEN
      default: 127.0.0.1
      hidden: true
services:
  relay:
    ports:
      - "${NODE_LISTEN:-127.0.0.1}:2025:2025"
```

When an app on a node is bound to it, MatOS sets the variable to `0.0.0.0`, deploys the provider again and gives the app the name of this machine (Settings, General)
instead of the container; the port is published under its own number. Without `nodeListen` such a binding is not made and the app keeps its own settings. The port
must be safe on the LAN: MatSMTP takes only the sign-in of a relay user there.

## What MatOS adds

MatOS renders the entry into one compose file (`ComposeRenderer`). For every service of an app it sets:

| | |
|---|---|
| `container_name` | `matos-<app>-<service>`: a stable name on the shared network |
| labels | `matos.managed`, `matos.app`, `matos.instance`, `matos.service` |
| networks | `default` plus the shared `matos` network, for the UI service and the services listed in `shared`. When the person chose other networks for the app (its own, a group: the variable `MATOS_NETWORKS`, docs/ARCHITECTURE.md "Networks"), those instead or as well, each `external: true`; a provider also joins the networks of the apps bound to it. The other services (a database, a worker) stay on `default` only |
| `ports` | `<host port>:<ui.port>` for the UI service, **only while no reverse proxy routes the app**; with Matcad the app publishes no port: under a domain it is `<app>.<domain>` on 80/443, without one Matcad's route service (`routes.service`) publishes `<host port>:<host port>` for it. The host port is picked by MatOS (`ui.hostPort` first, else a free one of the pool); nobody chooses it |
| `extra_hosts` | `<name>:host-gateway` when the settings name this machine by a DNS name (not an IP address, not `localhost`) and the service does not map that name itself: the apps reach each other's public addresses by it (an app of another maker asks MatIdentity at `http://<name>:8100/`). None for an app on another node |
| `x-matdock` | one block for the stack (name, description, category), so MatDock's launchpad shows it as an app |

**Services that share a block** (`environment: *env`, `<<: *common`): each service gets the block as its own before MatOS adds anything, so an addition is in its service only and
beside what the block says. What the bindings give the app (`MATSMTP_PASSWORD`, `MATIDENTITY_CLIENT_SECRET`) is therefore in the UI service alone. A worker that sends mail too names what it needs, in its own
`environment` or in the shared block (`MATSMTP_HOST: ${MATSMTP_HOST:-}`, `MATSMTP_PASSWORD: ${MATSMTP_PASSWORD:-}`, ...), and the entry lists it in `shared`, else it does not reach MatSMTP. The written file
has no anchors left. `extends: <UI service>` is resolved by Docker Compose, after MatOS: the service gets those variables empty unless it sets them itself, but also the UI service's port, which only
one of them can have. Use a shared block instead. `env_file: .env` takes everything MatOS writes for the app, these values too: name what a service needs instead.
