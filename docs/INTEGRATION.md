# Working with the other Mat projects (the engines)

MatOS sits on top of **MatDock**, **Matcad** and **Matddns** and talks to their REST APIs ([ENGINES.md](ENGINES.md)). Those APIs did not exist
(MatDock, Matddns) or lacked a few things (Matcad), so they were added **on a local branch `mattiverse-integration` in each repository**.
**Nothing was pushed or merged**: the branches are for you to review.

Built and verified on 2026-10-10 against real containers (images built from the branches as `matdock:mattiverse`, `matcad:mattiverse`, `matddns:mattiverse`).

## What the branches contain

| Repository | Branch | Added |
|---|---|---|
| **MatDock** | `mattiverse-integration` (13 commits) | `/api/v1` with `X-Api-Key` (`MatDock__Api__Key`): environments (ensure *local*), stacks (list, get, upsert, start/stop/restart/pull/redeploy/update, delete, logs), asynchronous operations with live output, bundle backups (back up, list, restore, delete, download as `.tar`) and bundle schedules with retention. `ManagedBy` on stacks and the badge *Managed by Mattiverse* (other values are shown as they are: *Managed by matos*). Local stacks keep compose and `.env` below the data volume. The `.env` is part of a bundle. CI also pushes `latest`; README documents the API and `MatDock__Admin__Seed`. 81 new tests. |
| **MatDock** | `feature/backup-targets-api` (2026-11-27, from `dev`) | Backup targets over the API (`/api/v1/backup-targets`: list, get, create, change, delete, test saved and unsaved), a new target kind **SFTP** (SSH.NET, password or key, host key pinned on first use), `managedBy` on targets, a target with bundles or a schedule is not deleted; apiVersion 5. MatOS's *Backups, Targets* is built on it. |
| **MatDock** | `feature/nodes-api` (2026-11-27, from `dev`) | The nodes of MatOS (docs/ARCHITECTURE.md "Nodes"): `GET /environments` names `managedBy`, port, user, the last message and the public key of a generated key; `PUT /environments/ssh/{name}` takes `managedBy` (the badge in the list of environments, migration `AddEnvironmentManagedBy`); `DELETE /environments/{id}?managedBy=` (not the local one, not with stacks or schedules); a restore into another environment, `volumesOnly`; apiVersion 8. Tests, README. |
| **MatDock** | `feature/volumes-api` (2026-11-27, from `dev`) | The volumes of MatOS (docs/ARCHITECTURE.md "Volumes and the file explorer"): `GET /volumes` with kind, mark, users, sizes (`?size=true`) and the settings of a share without its password; `POST /volumes` (local, SMB/CIFS, NFS with `managedBy` and a description as labels), `PUT` (a share made again with the same name, a blank password kept), `DELETE ?managedBy=`, a test of the settings or of a saved volume (mounted in a helper, listed, written); the files of a volume (`/volumes/{name}/files`: list, stat, read, download, upload, folder, move, delete), every path guarded with `readlink -f` below `/data` (no link out of the volume, also for MatDock's own file browser); apiVersion 9. Tests `VolumeSharesTests`, `VolumeFileGuardTests`. |
| **MatDock** | `feature/backup-plans` (2026-11-29, from `dev`) | The backup plans of MatOS (docs/ARCHITECTURE.md "Backup plans"): a bundle schedule with `cron` (with `CRON_TZ`), `manual` (by hand only, a trigger of its own), `stacks` and `volumes`, `keepDaily`/`keepWeekly`/`keepMonthly` (the tiers of restic's forget), its last run (`lastRunOk`, `lastRunBytes`, `running`) and `POST …/run`; the bundles name their schedule and their volumes; the volume backups over the API (list, back up one, restore into itself or as a copy, delete, download); a target kind **FTP/FTPS** (FluentFTP, the certificate pinned on first use); apiVersion 10. |
| **MatDock** | `feature/file-manager` (2026-11-30, from `dev`) | The file manager of MatOS (docs/ARCHITECTURE.md "The file manager"): the time of an entry (`modified` in a listing and a stat), a part of a file (`Range`, `206`), an upload in parts (`PUT …/files?append=true`), a copy within a volume (`POST …/files/copy`), copy or move between volumes (`POST /volumes/transfer`, never over something that exists, the root of a volume into an empty folder, `cp -a` onto a share without its owners), a zip of entries of one folder made as it streams (`GET …/files/archive`, tar to zip), a search below a folder (`GET …/files/search`, at most 500); apiVersion 11. Tests `VolumeFileManagerTests`. |
| **Matcad** | `mattiverse-integration` (4 commits) | `MATCAD_ADMIN_PASSWORD` (admin without the forced change, wizard done), `setupCompleted` in the settings API, anonymous `/healthz`, `app`/`version`/`apiVersion` in `/api/v1/status`, `managedBy` on routes, providers and authentications with the badge. README section *Provisioning (for Mattiverse)*. |
| **Matddns** | `mattiverse-integration` (4 commits) | A management API under `/api/v1` with `MATDDNS_API_KEY`: `sources`, `domains` (provider accounts with their records), `rules`, `run`, all as idempotent upserts, atomic and without a restart. `managedBy` with the badge, credentials never returned. `scripts/api-test.sh` (83 checks). README section *Management API (for Mattiverse)*. |
| **MatSMTP** | `feature/engine` (2026-10-19, built at the same time as MatOS's side) | The engine API under `/api/v1` with `MATSMTP_API_KEY`: status (with the SMTP port and TLS mode for the apps), relay users as idempotent upserts with `managedBy`, settings (`setupCompleted`, `defaultSenderDomain`); `MATSMTP_ADMIN_PASSWORD` seeds the administrator. [ENGINES.md](ENGINES.md) "MatSMTP" is the contract MatOS is built against. Until an image (`nightly` from `dev`, `latest` from `main`) carries it, the apps keep sending their mail themselves. |
| **MatDock** | `feature/host-updates-api` (2026-11-27, from `dev`) | The updates of the host's operating system over the API (`apiVersion` 7, after the backup targets (5) and the Task Manager (6)): `GET /api/v1/host/updates`, `POST …/check`, `POST …/apply` (every package, `apt-get upgrade --with-new-pkgs`, on the host's systemd), `GET …/runs/{unit}` (read from the host), `POST /api/v1/host/reboot` (`{confirm: "reboot"}`). Tests `HostUpdatesApiTests`, `HostUpgradeCommandTests`; its docs/UPDATE-MANAGEMENT.md section 18. Until an image carries it, Settings, Updates asks for an update of the engines. |

Each branch keeps working without MatOS: nothing changes unless the new environment variables are set. Where the behaviour differs from the first sketch of the
contract, [ENGINES.md](ENGINES.md) has been updated to what was built (schedule times are UTC, a record that a rule uses cannot be dropped, ...).

## To release it

1. Review and merge the three branches (`git -C <repo> log mattiverse-integration`), then publish the images as usual.
2. The catalog entries use `ghcr.io/real-ttx/matdock:release`, `matcad:latest` and `matddns:latest`. **Until those images carry the new APIs, MatOS falls back
   to its own `docker compose` runner for everything** (nothing breaks, but nothing shows up in the engines either); the *Engines* tab says "API not answering".
3. MatDock now also publishes `:latest` for release builds, so the catalog can move from `:release` to `:latest` if you prefer.

## Found while building it, not fixed

**MatDock**
- `docker-compose.yml` in the repository sets the admin username and password without `MatDock__Admin__Seed` (the README had the same mistake and was corrected).
- Relative bind mounts (`./x`) in a stack of the local environment point into the MatDock container, not at the host (also true before). Catalog entries use named volumes for that reason.
- A restore into a deleted stack makes compose warn that the volume was not created by Compose (it works). A backup with stopped containers stops them volume by volume.
- Deleting a single volume archive in the History can break the bundle it belongs to; restoring over a Git-based stack turns it into an inline stack; deleting a stack leaves
  its files in the stacks folder; a bundle interrupted by a restart stays *running* until it is deleted (possible after 6 hours).

**Matcad**
- If Caddy cannot be reached, a route `POST` still answers 200 and stores the route but reports `applied.ok: false` after about 6 seconds.
- `Matcad:Caddy:AdminUrl` is effectively ignored (the default `http://caddy:2019` wins), so the Caddy service must be reachable as `caddy` (the catalog entry names it so).
- A `POST` without `id` always creates a route (no upsert by host): MatOS looks the id up first.
- `GET /providers` returns credentials in clear text; the image has no `HEALTHCHECK` and no `curl`; a browser with an admin cookie calling `/api/...` while the wizard is open is redirected to `/Setup`.

**Matddns**
- A failing rule retries every 30 seconds and logs an error each time (about 120 lines an hour per rule); without an `appsettings.json` every request, including the health checks, is logged at *Info*.
- The UI adds a `*` record with the zone as its host name where the API stores the real `*.zone`; `SaveInternal` skips saving silently when an unreadable config could not be backed up; without `domain` on a record the zone is
  guessed as the last two labels (wrong for `example.co.uk`; MatOS always sends it).
- Dynamic (pattern) rules are not part of the API. There is no `arm64` image yet.

**MatIdentity** (no branch of its own for MatOS: its changes for MatOS went to its `dev`)
- **Changed on its `dev` (2026-11-27, not pushed): the account in MatOS's look.** `/Account/Profile` and `/Account/Security` opened with `?brand=<clientId>` (the links of
  MatOS's tabs Security and Password) are in the look of that branded client: the layout `_BrandedAccount` (its head `_BrandHead`, shared with `_SignIn`; a bar with
  *Back to MatOS*; no menu; with `hideIdentity` no word of MatIdentity, and the authenticator app names the app). Every tab, link, form and redirect keeps `brand`;
  only the link names it (`SignInBranding.AccountBrandAsync`), never the cookie of a sign-in, so MatIdentity's own account is unchanged. Tests: `BrandingTests`
  (the account opened from a link of the app), all 175 green. Its docs/ARCHITECTURE.md "Branded sign-in" and CLAUDE.md say so. Review and publish its image; until then
  the dev stack's MatIdentity (`ghcr.io/real-ttx/matidentity:latest`) ignores `brand` and shows its own shell (docs/ARCHITECTURE.md "The second step").
- **On its `dev` (0747e53, 2026-11-27, pushed): the authority of a binding is the issuer.** `identity.oidc` hands out
  `MATIDENTITY_AUTHORITY` exactly as the discovery document names the issuer, with the slash at the end (`Authority.IssuerOf`); before, a strict client (Vaultwarden)
  refused it. The values of an app connected by hand and Settings show it the same way. Tests: 176 green, one compares the binding with the discovery document.
  After the update every bound app gets the new value once (MatOS deploys it again at the next connect); MatPlatform reads it with or without the slash.
- Nothing tells a broker whether a person's second step is on (SCIM and `/api/v1` have no field for it), so MatOS's tab *Security* cannot show it.

## What MatOS does about the engines

The engine layer, its fallbacks and the clean-up MatOS does are in [ARCHITECTURE.md](ARCHITECTURE.md). In short: it only writes objects marked `managedBy: matos`, only deletes what it created,
reads status and logs from Docker, and keeps a user's change to a stack in MatDock when it updates.

## Other suggestions

### All apps that should open inside MatOS

MatOS shows one app at a time inside its own frame. These send `X-Frame-Options: SAMEORIGIN` or a CSP
`frame-ancestors` and are therefore offered with *Open in a new tab* instead: **Matcad, Matddns, MatDock, Matmon** (MatSplit reads `MAT_FRAME_ANCESTORS` since 0.8.0 and opens in the window).
MatFile, MatPlay and the nginx test app embed fine. An option on each app such as
`<APP>__AllowEmbeddingFrom=https://matos.example.com` (sets `frame-ancestors` to that origin only) would let them run in
the frame without opening them to everyone. (Matcad's route option *Allow embedding* removes the header for the public route,
which is wider than needed; MatOS leaves it off.)

### Conventions that would make the catalog simpler

- **`<APP>_ADMIN_PASSWORD`** on every app (MatFile, MatMail, MatTrakr, MatSplit, Matddns and now Matcad have it; MatPlay, MatCMS, MatBu
  start as `admin`/`admin`; MatPaper, MatDo and Matgate use a first-visit wizard).
- **`/healthz`** returning `200` anonymously (MatPaper, MatPlay, MatCMS, MatDo, MatTrakr have none).
- **An `x-matos` block in each project's own compose file**, so the catalog entry comes from the app's repo and cannot
  drift from it ([CATALOG.md](CATALOG.md)).
- **MatPaper**: the database password is the fixed `matpaper`; an environment variable for it would allow a generated one.

Not in the catalog: **msBi** (no anonymously pullable image), **Matgate** (four containers plus a browser farm),
**Matstat** (local build and MSSQL), **Matcat** (the old name of Matcad).

## Other findings

- **Port 8030**: the first choice, 8020, is the default of the *Schulio* project (`Schulio/docker-compose.yml`, `SCHULIO_PORT=8020`),
  which was running on the development PC. 8030 is used by no project in the development folder and was free on that PC.
  `MATOS_PORT` still changes the host port if it is ever taken.
- `Prompt-Docker-Init-Mattiverse.txt` and `Prompt-Docker-Init-MatDock.txt` in the development folder are verbatim copies of the
  MatSplit prompt (port 4774, "Projektname: MatSplit"). MatDock really uses 4455.
- Host ports used by more than one project (found while collecting the catalog): `9101` (MatCMS and Feusys.Web),
  `9262` (TabSale and TapSale), `4433` (Matcad and the old Matcat), `80`/`443` (Matcad and the Caddy inside the stack of the older matOS desktop).
  MatOS picks a free port from its pool when the preferred one is taken and warns about the fixed ones.
- **The older matOS desktop** (repository Real-TTX/MatOS-legacy, archived) and this app overlap in purpose (see [ARCHITECTURE.md](ARCHITECTURE.md)). Since the rename
  they share their Docker names and their image: both are the compose project `matos` with the service and container `matos`, the volume `matos_matos-data`
  and the shared network `matos`, and both name `ghcr.io/real-ttx/matos` (the older desktop's workflows publish it). They **cannot run side by side** on
  one host any more. **Decided (the owner, 2026-11-26): the older desktop is retired**: repository `Real-TTX/MatOS-legacy` (archived), images
  `ghcr.io/real-ttx/matos-legacy`; this app publishes `ghcr.io/real-ttx/matos` (and for a while also `ghcr.io/real-ttx/mattiverse`, `LEGACY_IMAGE_NAME` in `build.yml`).

## Vaultwarden (tested end to end on the dev stack, 2026-12-01)

Installed from the store on the dev stack (no domain: `http://pc-terminal:8222`, MatIdentity at `http://pc-terminal:8100/`), Vaultwarden 1.37.5 with web vault
2026.10.1 (`vaultwarden/server:latest` has the single sign-on since 1.35). `MATOS_E2E_VAULTWARDEN=1` (`MATOS_E2E_ONLY=vaultwarden`) repeats it.

**Works** (after the fixes below): the install and its health; `DOMAIN` from `MAT_PUBLIC_URL`; the single sign-on through MatIdentity (the issuer with its slash, PKCE,
a refresh token through `offline_access`, so the apps stay signed in past MatIdentity's 30 minutes): a new person gets an account, sets a master password, and in a second
browser the single sign-on leads to the lock and the master password opens the vault; its mail through MatSMTP (`/admin/test/smtp`, the invitation mails); the admin page
`/admin` with a generated token (shown to administrators on the page of the app); `/api/config` (its vault is the public address), `/identity/connect/token`, the
notifications hub as a WebSocket through Matcad; the window (desktop and phone); a backup through MatDock (a bundle, the container stopped) and a restore as a copy (the
vault's database in the new volume); the Update of the app in Settings, Updates; uninstall with its data: no container, volume or route left, its client in MatIdentity
deleted, its relay user in MatSMTP deleted (soft, `UpdateState` 0); MatDock keeps the stack folder (known, above).

**Fixed**:
- *The containers did not know the name of this machine.* The settings name it `pc-terminal`; the app asks MatIdentity at that address server to server, and Docker's
  resolver does not know it: "Failed to discover OpenID provider". Every app of another maker failed this way on an install without a domain. `ComposeRenderer` now gives
  every service `extra_hosts: <name>:host-gateway` (not for an IP address, `localhost`, or an app on another node).
- *The session ended after 30 minutes*: without `offline_access` MatIdentity gives no refresh token, and Vaultwarden ties its session to it. `SSO_SCOPES` asks for it.
- *It never opened in the window*: Vaultwarden sends `frame-ancestors 'self'`. The entry passes `MAT_FRAME_ANCESTORS` as `ALLOWED_IFRAME_ANCESTORS`.
- *The store promised "No new password to remember"*: `signInNote` says the vault keeps its master password.
- *The note said `localhost` works*: the web vault refuses every API address that is not https, `localhost` too ("Insecure URL not allowed. All URLs must use HTTPS"),
  and in a frame of a page on http it says "You are not using a secure context". `ui.https: true`: the store and the page of the app warn without a domain, and the app opens
  in a new tab while MatOS is opened over plain http.
- *The admin page was off*: a generated `ADMIN_TOKEN`; `IP_HEADER: X-Forwarded-For`, so its log and lockout see the visitor, not Caddy.
- *The owner could not use the single sign-on*: Vaultwarden lets in only `email_verified: true` ("You need to verify your email with your provider"), and the owner's account
  from the first start (the dev account `admin` too) was never confirmed, with no mail server often no way to. MatIdentity's action `confirmEmail` (branch
  `claude/confirm-email`, Real-TTX/MatIdentity#1) lets an administrator vouch for it: the hand-over of the owner runs it, and People offers it while an address is not confirmed. A person invited
  from People confirms it by the link of the invitation.

**Still limited**:
- **Without a domain it cannot be used.** On an install reached only at `http://<host>:<port>` the web vault refuses to start, and so do the Bitwarden apps; MatOS now
  says so before the install. HTTPS for a port route (Caddy's own CA in Matcad, with the warning of an unknown certificate and the CA installed on each phone) would be a
  change of Matcad and of how MatOS addresses an app; not done. The free address (`<name>.my.mattiverse.de`) or an own domain is the way.
- The browser extension and the mobile apps were not run; their API (`/api/config`, `/identity/connect/token`, the hub) answers as they need. They need a certificate they
  trust: the free address and an own domain have one.
- Under a domain an app asks MatIdentity at `https://matidentity.<domain>` through the public address of this machine; a router without hairpin NAT breaks that (not tested).
- The owner of an install made before `confirmEmail` stays unconfirmed until an administrator counts the address as confirmed in People (needs the new MatIdentity), or the
  person confirms it by mail in MatIdentity's account. MatIdentity's invitation says "scim has made you an account" (the broker's caller name).

## The Mat apps in the store (surveyed 2026-11-27)

Every Mat app of the development folder with a published image, read on the branch its `:latest` image is built from (`main` everywhere; `dev` builds `:nightly`).
**Sign-in**: reads `MATIDENTITY_*` (the MatPlatform kit: callbacks `/signin-oidc`, `/signout-callback-oidc`, `/signout-backchannel`; its login page goes straight on to
MatIdentity unless `?local=1`). **Mail**: really sends mail through `MATSMTP_*` (every app on the kit reads them, only these send). **Window**: reads `MAT_FRAME_ANCESTORS`
(the entry names it, so MatOS writes no frame headers on its route); without it MatOS sets `frame-ancestors` on the route unless the app sends a CSP of its own.

| App | State | Sign-in | Mail | Window | `/api` | What is missing |
|---|---|---|---|---|---|---|
| MatBoard, MatDrive, MatOffice, MatShape | beta | ✅ | ✅ | ✅ | ✅ | an end-to-end test through MatOS |
| MatBu | beta | ✅ (`/Login`) | ✅ | ✅ | ✅ | the same |
| MatDo, MatCloud, MatPaper | beta | ✅ | – | ✅ | ✅ | the same (MatPaper's database password is fixed in its config) |
| MatSplit | beta | ✅ | – | ✅ | ✅ (MatPlatform 2.4.0) | the same; since 0.8.0 (on `:latest` since 2026-11-29): `MAT_FRAME_ANCESTORS`, a launcher, quick actions and three widgets for administrators, `/Admin/Connections`, health at `/api/health` |
| MatPhoto, MatContactHub, MatDown, MatRegistry | beta (new) | ✅ | ✅ | ✅ | ✅ | the same; MatRegistry: `docker push` of big layers through Matcad is untested, remote pushes need HTTPS (a domain); MatContactHub publishes LDAP on 389/636 |
| MatGame | beta (new) | ✅ | – | ✅ | ✅ | pictures (its repository has none) |
| MatGit | beta (new, 2026-11-30) | ✅ | ✅ | ✅ | ✅ (MatPlatform 2.4.0) | an end-to-end test through MatOS: git over HTTP through Matcad (big pushes; over plain http the access token travels unencrypted, a domain gives HTTPS) and over SSH. It publishes SSH on 7022 as a fixed port (`SSH_PORT`, moved to the next free port when another container holds it) and passes the same port as `Ssh__PublicPort`, so its clone addresses follow by themselves (on `:latest` since its build of 2026-12-03). Its SSH clone addresses name the host of its web address: through the tunnel of the free address SSH reaches MatGit only in the own network, under an own domain the router forwards the port. |
| MatVote | beta (new, 2026-12-01) | ✅ | ✅ (invitations) | ✅ | ✅ (MatPlatform 2.4.0) | an end-to-end test through MatOS: the sign-in of an owner through MatIdentity, an invitation through MatSMTP, and a vote through the link `/v/<token>` from a browser without an account (MatVote serves the link's pages, results and QR code anonymously; MatOS puts no authentication on its Matcad routes, so nothing is needed in front). The link and the invitations name `MAT_PUBLIC_URL`, so voters outside the own network need a domain or the free address. The administrator `admin@matvote.local` is seeded from `MATVOTE_ADMIN_PASSWORD`. `:latest` is release 0.1 (public image) |
| MatRoom | beta (new, 2026-12-06) | ✅ | ✅ (a project by mail) | ✅ | ✅ (MatPlatform 2.5.0) | an end-to-end test through MatOS: the sign-in through MatIdentity, a project by mail through MatSMTP, and the AI through MatAi (the first app that consumes `ai.openai`: a binding gives it `MATAI_URL`, `MATAI_KEY` and `MATAI_MODEL`; a sketch asks for MatAi's standard virtual model `vision`, the rest for `MATAI_MODEL`). The link of a shared project (`/s/<token>`) is anonymous in MatRoom itself and names `MAT_PUBLIC_URL`. The administrator `admin@matroom.local` is seeded from `MATROOM_ADMIN_PASSWORD`. `:latest` is release 0.1 (public image) |
| MatDesk | beta (new, 2026-12-08) | ✅ | ✅ (a link for a new password) | ✅ | ✅ (MatPlatform 2.5.0) | an end-to-end test through MatOS: the sign-in through MatIdentity, a link for a new password through MatSMTP, and QuickDesk and ThixDesk through the route (the Desk-API on port 7093: `/api/desk`, `/app/api`, `/desk/quick`, WebSockets). No administrator is seeded: the first visit asks for the generated `MATDESK_SETUP_CODE` and makes the first account. QuickDesk needs the https address (`MAT_PUBLIC_URL`) in the name of its file. `:latest` is main of the private repository until it is public |
| MatFig | beta (new, 2026-12-14) | ✅ | ✅ (a link by mail) | ✅ | ✅ (MatPlatform 2.6.0) | an end-to-end test through MatOS: the sign-in through MatIdentity, a link for a client by mail through MatSMTP, and the AI through MatAi (`ai.openai`: a binding gives it `MATAI_URL`, `MATAI_KEY` and `MATAI_MODEL`; generate, a screen from a picture and changes to the selection, while no profile of its own is active). The link for a client (`/s/<token>`) is anonymous in MatFig itself and names `MAT_PUBLIC_URL`. The administrator `admin@matfig.local` is seeded from `MATFIG_ADMIN_PASSWORD`. `:latest` is release 0.1 (public image) |
| MatBi | beta (new, 2026-12-25) | ✅ | ✅ (invitations, reports, alarms, failed imports) | ✅ | ✅ (MatPlatform 2.7.0) | an end-to-end test through MatOS. Tested on 2026-12-25 with the published images of MatIdentity and MatSMTP and their bindings: the sign-in with the roles `admin`, `creator` and `member`, the link to an account that is there already, the sign-out on both sides and an invitation by mail; with MatAi both ways (`ai.openai`, `ai.tools`) on 2026-12-24. The administrator `admin@matbi.local` is seeded from `MATBI_ADMIN_PASSWORD`. |
| InvoiceMesh | beta (new, 2026-12-26) | ✅ | – (sends none; its mailboxes, which invoices come from, are set up in it) | ✅ | ✅ (MatPlatform 2.7.0) | nothing known. Tested end to end on 2026-12-26 on a MatOS that was just set up at the address of its machine over plain http: installed from the store, opened by its icon and signed in through MatIdentity without a password (the owner with the role `admin`, a second person with `user`), documents read, its overview through `/api`, the sign-out on both sides; and the image for arm64. Not tested: under a domain, a real mailbox and a NAS. No administrator is seeded: with MatIdentity whoever has the role `admin` is one, without it the first visit asks for the generated `INVOICEMESH_SETUP_CODE`. Its pages are in German |
| MatFile, MatPlay, MatTrakr, MatMail | beta | ✅ | – | route headers | ✅ (kit 1.4) | `MAT_FRAME_ANCESTORS` (kit 2.x); MatMail's note "not in the window" may be stale (it sends no CSP of its own) |
| MatNotes, MatBill, MatTicket, MatPhone, MatCan | alpha (new) | – | – (own settings) | – (`frame-ancestors 'self'`) | – | the MatPlatform kit: the one sign-in, `MAT_API_KEY` and `/api`, `MAT_FRAME_ANCESTORS`, a seeded administrator (today the first visitor becomes it); MatPhone publishes SIP 5060 and RTP 6100-6199/udp |
| MatCMS Cloud | beta | ✅ (`/login`) | ✅ | ✅ | ✅ (MatPlatform 2.4.0) | released with MatCMS `main` on 2026-11-27 (`matcms-cloud` 1.14.262); see "MatCMS Cloud" below |
| MatCMS | beta | ✅ (`/login`, back-office admins only; members stay local) | ✅ | – | – | the end-to-end test through MatOS (sign-in and mail since Real-TTX/MatCMS#6, both optional in the image, `/login?local=1` always stays); no `/api`, so its entry says what it consumes: `cms.cloud` (a site joins a MatCMS Cloud installed beside it, `matcms` 1.13.405), `identity.oidc`, `mail.smtp` |
| Matmon | alpha | – | – (own settings) | – | – | the kit; its entry no longer claims `mail.smtp` (the image never read `MATSMTP_*`, the binding only made a relay user) |
| MatDesign | alpha | – | – | – | – | – |
| MatAi (an engine since 2026-12-01) | beta | ✅ | ✅ (the reports of its automations, MatAi `main` since 2026-11-29) | ✅ (`MAT_FRAME_ANCESTORS` since 2026-12-01: MatPlatform 2.4.0 replaces the `frame-ancestors` of its own CSP; not yet seen in the window) | ✅ (MatPlatform 2.4.0, provides `ai.openai` and `ai.tools`: MatOS binds its own `/mcp` to it) | tested end to end through MatOS on 2026-11-29 with the published `ghcr.io/real-ttx/matai:latest` (installed, one sign-in, a report mailed through MatSMTP, an agent with MatOS's tools through `ai.tools`): beta; next, the first app that consumes `ai.openai` |
| MatBiz | preview (the rebuild, branch `next`) | ✅ (in the code) | ✅ (in the code) | ✅ (in the code) | ✅ (MatPlatform 2.7.0) | a release: `:latest` is still the old Matbiz (repository `Matbiz-old`), the CI of `next` publishes only the preview `ghcr.io/real-ttx/matbiz-next:next`; pictures of the rebuild. Its `/api` also names `ai.openai`, which nothing in MatBiz uses yet |

Not in the store: **MatHub** (its image is private), **MatGame2**, **Matarchive**, **Matlan**, **Matstat** (no image).

Changes made to the entries with the survey: `ui.signIn` for MatPlay, MatSplit, MatTrakr, MatMail, MatPaper, MatBu and MatAi (MatFile opens its sign-in by itself);
`MAT_FRAME_ANCESTORS` named for the apps that read it; the icons of MatPaper, MatMail, MatBu and MatTrakr (an SVG now) taken from their repositories; pictures for every app
that has some. No app repository was changed.

## MatCMS Cloud

The control plane of MatCMS websites (versions, notifications, profiles and sync) is `src/MatCMS.Cloud` in the **MatCMS** repository (one change set with the
instance side, `src/MatCMS`), released as `ghcr.io/real-ttx/matcms-cloud` by MatCMS's `cloud-release.yml` (`main`, `:latest`) and `cloud-dev.yml` (`dev`). The standalone
repository `Real-TTX/MatCMS.Cloud` is an older snapshot (August 2026) of the same app: it is not the source of the image (GHCR refuses its workflows, the package
belongs to MatCMS) and nothing of the integration is there.

The integration (MatCMS branch `feature/matos-integration`, merged into MatCMS `dev` and released with `main` on 2026-11-27):

- **The platform contract** in the cloud: MatPlatform 2.4.0 copied to `src/MatCMS.Cloud/MatPlatform`, `/api` (id `matcmscloud`, the roles `admin` and `operator`, tiles
  for the websites), `/api/health`, `/api/bindings`.
- **The sign-in through MatIdentity** (`identity.oidc`): `/login` goes straight on to MatIdentity, the local form stays at `/login?local=1`; the first person through
  MatIdentity is the cloud's administrator, everyone after an operator (MatIdentity's `role` wins when it sends one); an account with the same address is linked only after
  its own password and second factor; the back-channel logout ends the cloud's cookie. The seeded account `admin` gets its password from `MATCMSCLOUD_ADMIN_PASSWORD`.
- **The mail through MatSMTP** (`mail.smtp`, sender `cloud`): every notification and every mail the cloud relays for its sites; the SMTP settings are fixed while it is set.
- **`cms.cloud`**, a key capability the cloud provides: the broker binds every app that consumes it (MatCMS's entry says so, MatCMS has no `/api`) and passes
  `MAT_CMS_CLOUD_URL`, `MAT_CMS_CLOUD_INTERNAL_URL` and `MAT_CMS_CLOUD_KEY`. The site posts its registration to `POST /api/provides/cms.cloud/register` with the key as the
  bearer token and lands in the cloud's default profile, as with that profile's join code; after that it is the ordinary instance protocol. No code in MatOS knows either app.
- **No Docker socket** in the entry: MatOS updates the sites it installed, so the cloud classifies them as remote and only reports an update. The cloud's own local
  updates (and its hosting on this Docker) need the socket; a catalog copy can add it.

Open: the capability `cms.cloud` belongs into MatDesign's docs/PLATFORM.md table of capabilities; the cloud has no Connections area page (`<mat-connections />`, its
admin is not MatUi's shell yet); MatCMS itself has no `/api` (its entry says what it consumes).
