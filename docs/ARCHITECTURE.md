# Architecture and decisions

This page records the questions that shaped MatOS and the answers, so they do not have to be argued again.

## What MatOS is: a layer on top of six engines

MatOS is **not** a second Docker manager with its own copy of everything. It is the thin, friendly layer on top of six programs
that each **own** one part of the configuration:

| Engine | Owns | MatOS adds |
|---|---|---|
| **MatDock** | stacks (compose + env), containers, backups, schedules, updates | the store, one-click installs, the launcher |
| **Matcad** | routes, certificates, DNS providers for certificates, logins | a route `app.example.com` for every app |
| **Matddns** | sources of the IP, DNS records, rules | the DNS record `app.example.com` for every app |
| **MatIdentity** | people, groups, the apps and who may open them | one sign-in for every app (a client per app) and for MatOS |
| **MatSMTP** | relay users, the accounts mail leaves through, rules, the queue | one relay user per app that sends mail (`mail: {}`) |
| **MatAi** | AI providers and models, routing policies, the clients (a key per app), a chat, assistants, agents | one client per app that consumes `ai.openai`, and the AI of the App Builder |

MatOS itself keeps what no engine knows: users, roles and sessions, shared links, the catalog, the wizard's choices, which catalog
entry an app came from, and where it sits on the home screen. Everything else lives in the engines and **is visible and editable there**: open
MatDock and the apps are stacks marked *Managed by matos* (`managedBy: matos`), open Matcad and they are routes, open Matddns and they are records, open MatIdentity and they are apps, open MatSMTP and they are relay users, open MatAi and they are clients.

The six are **fixed parts** of MatOS (`EngineIds.All`, `core: true`; the wizard installs them in that order, MatDock first because it deploys the others, MatAi last because it signs in through MatIdentity and mails through MatSMTP; they cannot be uninstalled from MatOS except a failed install, to start over). MatAi became the sixth on 2026-12-01 (the owner; it was an app of the store the first start installed, see "MatAi").
Other tools in the store (Nextcloud, Immich, Jellyfin, Vaultwarden, Paperless-ngx, Uptime Kuma, Home Assistant, Portainer, ...) are apps of other makers: their entries connect
the sign-in and the mail where the app reads them from its environment or a command (docs/CATALOG.md "Apps of other makers"), nothing deeper. The contract between MatOS and the
engines is [ENGINES.md](ENGINES.md).

| | MatOS (this app) | matOS (the older desktop, now Real-TTX/MatOS-legacy, retired) | MatDock |
|---|---|---|---|
| Idea | A launcher: one app at a time, like a phone | A desktop in the browser: windows, taskbar | A Docker manager for many hosts over SSH |
| Strength | Installing the Mat apps, the setup wizard, mobile | Rich desktop, file explorer, task manager | Stacks, volumes, backups, terminal, many hosts |

## How an app is installed, updated and removed

1. The page validates the form and records the app (`InstalledApp`, state *installing*); a **job** does the rest (see below).
2. `ComposeRenderer` turns the catalog entry into **one compose file**: the entry's services plus what only MatOS knows (container
   names, labels, the shared network, the published port of the UI) and an `x-matdock` block, so MatDock's launchpad shows the stack as an app.
   Next to it a `.env` with the answers of the form.
3. `StackEngines` picks the engine that **runs** the stack: **MatDock** once its API answers (`apiVersion >= 1`), else MatOS's own
   `docker compose` runner (`LocalComposeEngine`). MatDock itself is always deployed by the local runner, because nothing can deploy it before it exists.
   The app remembers its engine (`InstalledApp.Engine`).
4. **The images first** (`ImagePreflight`): MatOS pulls every image of the stack itself. One that cannot be pulled stops the install there, with what the
   registry said and what to do ("it is private, or it was not published yet"), before the engine has a stack of the app: a retry or a removal finds nothing half made.
   An image this machine has a copy of is used from there when the registry refuses it or does not answer (built on the host, no internet); `pull_policy: never` is
   taken from this machine only.
5. The stack is created in MatDock (`PUT /stacks/matos-<app>`, `managedBy: matos`) and deployed without a second pull; the output of MatDock's operation is
   forwarded to the job's log. A deploy for new variables (a binding) does not pull either: only *Update* brings newer images.
6. The provisioners and publishers then connect it: the route in Matcad, the record in Matddns.
7. The **broker** binds it (MatDesign docs/PLATFORM.md "Bindings", docs/APP-MODEL.md): see "Bindings between the apps" below.

**A port that another container holds does not fail the install** when a variable names it (MatSMTP's `SUBMISSION_PORT`): the app gets the next free port and the log says so; a port written as a number (Matcad's 80 and 443) stays, with a warning.

**A failed install can always be tried again or removed.** *Try again* runs the install once more (a port taken since is planned anew). *Uninstall* of an app
whose install failed does not depend on what is missing: an app without containers has no final backup (there is nothing to back up), a backup that fails is a
warning, a route or DNS record that cannot be removed is a warning, and when the engine cannot remove the stack but no container of the app is left, MatOS
removes the app all the same (and its volumes when the data is to go). A job that MatOS's restart interrupted leaves the app *failed*, not *installing*.

**Reading goes through MatDock too** (the owner's rule of 2026-11-14: MatOS asks the engine and does nothing itself; before that every read went
straight to Docker). What the pages show of the runtime comes from `RuntimeReader`: the containers and the state of the apps (`GET /stacks`, the stacks named
`<prefix>-<app>`), the log of a container (`GET /containers/{name}/logs`) and the host (`GET /environments`: the version of Docker, processor, memory, disk).
Docker is read directly (the labels `matos.managed`, `matos.app`, `matos.instance`, `matos.service`) only while there is nobody to ask:
before MatDock is installed, while it does not answer, and inside a job (the runner checks what it just deployed), so the launcher never goes blind.

**The user may change the stack in MatDock.** MatOS stores a semantic hash of the compose it deployed (`ComposeSha`: parsed YAML, key order
and formatting do not matter; the stored value must survive a new version of YamlDotNet, a test holds one made with 16.3.0). An update compares it with the stack as MatDock has it now; if they differ the update **keeps the user's version**
(pull and re-create, no rewrite) and says so in the log. In the Files tab the app shows the stack as its engine has it. An update that does not work is never
left half done: the definition it brought is put back ("The updates of the apps").

**Without an engine API** (an older released image, or MatDock not installed yet) everything keeps working through the local runner; the
Engines tab in the settings says which engine is connected.

**After a lost database or a restore in MatDock**, `AppReconciler` takes the stacks that MatDock holds with `managedBy: matos` back as apps:
the stack carries everything (catalog block, compose, variables), also the volume the person chose for a data folder (an external volume there; the name in
the stack counts, also one written in MatDock by hand). Only the port of an app that Matcad serves is not in its stack: Matcad says it (the port route that is the
app's binding), else the app gets a free one, and so does an app an earlier MatOS took back without one. A stack that cannot be read as an app is left alone with the reason in the log; it never keeps the others from being
taken back, nor does a stack or a node MatDock does not answer for: the next run takes that one (*Settings, Engines, Look for apps in MatDock*), and a restore that ends
like this is a failed job that says so (`AppReconcilerTests`).

## Settings, Updates

The owner, 2026-12-01: "Update Seite vereinheitlichen ... Mehr Zusammenfassen ... Einzelne Apps kann man auch nicht [updaten] ... es sollte ein Update ALL geben".
One page for every update (`Pages/Settings/Updates`), built from the toolkit's card, accordion and list (`mv-upd-*` in `css/matos.css`):

- **On top, the summary**: the headline (`UpdateAll.Headline`) counts what is known to be new (*N updates available*); without any it says what is wrong before
  it ever says *Everything is up to date*: *An update did not work*, *Not everything could be checked*, *This computer needs a restart*, *Not checked yet*, and
  *MatOS and your apps are up to date* when this computer (or a node) is one MatOS cannot update. The nodes count as this computer does: a node that is offline
  makes *Not everything could be checked*, a node that waits for a restart *vm1 needs a restart* (two computers or more: *2 computers need a restart*). Under it
  what Update all takes (*3 apps (1 could not be checked), vm1 (3 updates), this computer (12 updates), MatOS*), when the oldest of the looks was, and a line
  for each thing that did not work or could not be checked, with where to look (`UpdateAll.Notes`: failed apps, MatOS put back, apps or MatOS not checked, a
  node offline (*Update all leaves it out*), failed or not checked, why this computer or a node is left out (`UpdateBadges.HostReason`), a restart). **Check
  now** looks at all of them at once (MatOS at once, this computer, each node MatDock reaches and the apps as jobs; it keeps `data-app-command="check-updates"`
  for the app menu). **Update all** is the one primary button.
- **Update all** (`Core/Updates/UpdateAll.cs`, pure apart from its job, `UpdateAllTests`) is one job *Update all* in a safe order: the apps with something new
  (whatever their choice for the night: off is about the night, a click takes what the page shows) and those whose look could not tell (`AppUpdateRules.Unsure`,
  a private image such as MatDock's, MatIdentity's or MatSMTP's; not when set to off), the engines first, as the night does; then **each node** MatOS can update
  unattended with something waiting, one after the other (its part `AutoUpdate.NodeSection`, `--- The node <name>`; one that fails does not stop the others; a
  node that is offline is left out and the question says so; never a restart of a node either; nodes alone never lock the screen); then this computer (only when MatOS can
  update it unattended: apt, MatDock answered, the check worked, nothing runs there; **never a restart**: whether its updates will need one is known only once
  they are in, so the question says *if* they need one it stays a click under *This computer*, and *already* when one is needed now), then MatOS itself last,
  because it restarts. The question before it says the order. The job has the lines of the night (`AutoUpdate.HostSection`, `SelfSection`), so the update
  screen locks for this computer and MatOS as it does at night (`UpdateScreen.Sequence` follows the one of the night and *Update all* that runs, then the one that
  waits, never a waiting one over a running one) and the page says which part runs (`UpdateAll.Phase`: apps, nodes (*Updating vm1 ...*, `UpdateAll.NodesStarted`),
  host, matos; `AppUpdateRules.Progress` does not count those parts as apps). If Docker is among the updates of this computer, MatOS restarts with it and its
  own part waits for the next click.
- **Nothing twice**: what a job of several updates takes (*Update selected*, *Update all*, the night) is kept by the id of the job (`UpdateBatches`, a singleton in
  memory like the queue of the jobs; set when the page queues it and by the job itself). While it waits every part of it is *In line*; while it runs, the apps
  it has not begun yet (`AppUpdateRules.Started` reads its log), each node before its part (`UpdateBatch.Nodes`), this computer before its part and MatOS before its part. Their Update, *Install updates*,
  *Update MatOS* and Update all leave them out, and a second *Update all* is refused while one waits or runs (any of them, not only the one the page follows).
- **A backup only when it is needed**: with *back it up first* an app is backed up before its update only when it has something new or its look could not tell
  (`AppUpdateRules.BackupNeeded`); an update of one or several apps looks at them first (`AppUpdateService.UpdateManyAsync`; the night has just looked), so an
  Update of an app that is up to date neither backs it up nor stops it, and the engine changes nothing.
- **Below, a folding block each** (`details.mat-accordion__item`): *MatOS*, *This computer*, one per node by its name ("The updates of this computer", "Every
  node"), *Apps*, *Automatic updates*. Folded, a block says its state in one
  word (`UpdateBadges`: up to date, N waiting, failed, checking, updating, in line, restart needed, offline (a node); a computer MatOS cannot update says why: *Engines too old*,
  *No answer*, *Another MatDock* (a node: *Not supported*), *Not by MatOS*, with the reason as the line beside it); a block with something waiting, failed, running or a restart needed
  opens by itself. While anything runs only the marked parts read themselves again (`data-live` on the head of a block, what MatOS and this computer show, the
  line of the apps, and each app's words and its state with Update), never a part with a choice of the person in it: the selection, an open *Details* and a
  folded log stay as they were.
- **Apps**: every installed app and engine as a row (its icon, what is new: `web: caddy:2.10 → caddy:2.11`, a newer image, one downloaded that waits to be
  started; problems in plain words; how the last update ended; for an app set to off that it is not looked for at night and when it was last checked), its state,
  and **its own Update** (also for an app that looks up to date, could not be checked or is off: `AppUpdateRules.Request`). What a look found for an app set to
  off is shown like any other (*Check this app* looks at it); only one never looked at says *Not looked for*. One app is the app's own job (`Update <name>`, with
  the app: its page and the Apps list see it); a check per app for *Update selected* (*Select all*, *N selected*: the toolkit's bulk bar), one job for the
  selected. A click while that app updates already says so instead of doing nothing. The line under the head says only what the pill does not (*2 with updates,
  1 failed, 1 could not be checked*: `UpdateBadges.AppsLine`). *Details* under a row, across its width: when and by whom it was checked, the last update, *At
  night* (the app's `AppUpdatePolicy`) and *Check this app*; on a phone the state and Update stay right under the app's words, above *Details*.
- **Why single apps could not be updated before**: the page offered a choice only to the apps whose last look had found something (and that were not off),
  pre-ticked, behind one *Update the chosen*; every other row was only a link. An app that looked up to date, could not be checked (a private image) or was off had
  no Update here at all, and a click while any look or update ran did nothing without a word. The job of the page also had no app, so the app's page did not
  see it. An app whose engine finds nothing newer now says *Nothing new to install* (`AppUpdateRules.NothingNew`) instead of a bare "up to date".
- Checked in the browser with simulations (`POST /api/updates/screen/simulate?kind=apps|all`, Development only; *all* has a part of a simulated node) and,
  against a running stack, the Update of one app with nothing new (`MATOS_E2E_UPDATE_APP`, `tests/e2e/run.js`, `MATOS_E2E_ONLY=updates`); with a node under
  *Settings, Nodes* its block and its page, and its simulated restart that locks nothing (`MATOS_E2E_ONLY=restart`).

## How MatOS updates itself

The apps and the engines update through their engine (above). MatOS itself runs from the release compose file (or one `docker run`), outside MatDock,
and a container cannot re-create itself: stopping it ends the process that would start the new one. Settings, *Updates* (`Pages/Settings/Updates`,
`Core/Updates`, "Settings, Updates" above) has its block.

- **Is there a newer MatOS?** (`SelfUpdateService.CheckAsync`, every six hours from `AutoUpdateService` and by *Check now*.) MatOS reads the image its
  container was created from (`Config.Image`, e.g. `ghcr.io/real-ttx/matos:latest`: the tag is the channel, `latest` on main, `nightly` on dev), the digest
  it was pulled under (`RepoDigests`, the entry of that repository), and asks the registry for the digest of the tag now (`RegistryClient`: `HEAD` of the
  manifest with an anonymous token, short timeouts, never an exception). Another digest, or a newer image of the tag already pulled on this machine, is a
  new version: an administrator sees a mark on *Settings* in the dock (it opens *Updates*) and a dot on *Updates* in the menu. An image built on this
  machine has no digest to compare: the page says so. A registry on this machine (`localhost:5000`) is asked at `host.docker.internal` too, from inside Docker.
- **Update MatOS** is a job (`AutoUpdate.Self`, `SelfUpdateService.RunAsync`): it pulls the image of the tag (an image that is not newer ends it there,
  nothing restarts; `SelfUpdateService.PullAsync` stops a pull that says nothing for `PullStallLimit`, 15 minutes: Docker prints a line per part as it changes,
  so that long a silence is a lost connection Docker keeps waiting on, and without the limit the job and the update screen waited for the job's time limit, hours), tags the running image `<name>:previous`, copies the database (`VACUUM INTO /data/self-update/matos-before-update-<time>.db`, the
  last three kept) and backs up the data volume (`/data/self-update/matos-data-before-update-<time>.tar.gz`: the settings, the keys, the compose files of the
  apps and the catalog, without the backups of the apps; the last three kept; the owner's choice of 2026-11-27), notes the update in `system.json` (`Updates.Pending`) and starts **a helper**: a container of the *new* image with
  `--volumes-from` MatOS (the data volume and the Docker socket), `--rm`, no restart, running `MatOS.Web.dll --self-update <container>`
  (`SelfUpdateHelper`). The job ends; the helper waits five seconds and talks to Docker's Engine API over the socket (`DockerEngineApi`): it stops MatOS,
  renames it `<name>-previous` (restart policy off), creates the container again from the new image with the same settings (`ContainerRecreate`: the name,
  ports, binds and volumes, also a volume nobody named, so `/data` is never replaced by an empty one; the networks with their aliases; the restart policy;
  the variables and labels of the compose file, without the old image's own values, command and health check, so the new image's count; a host name that was
  only Docker's id is dropped, MatOS finds itself by it), starts it and waits up to four minutes for its health check.
  Healthy: the `-previous` container goes (its image stays as `:previous`). Not healthy, stopped, or not creatable: the new container goes, the database copy
  is put back (the new version may have migrated it), the old container gets its name and restart policy back and starts. The helper writes its log to
  `/data/self-update/last.log` and the outcome to `result.json`; the MatOS that runs next takes it over (`TakeOverResultAsync`: `Updates.Last`, shown on the
  page with the log; a helper that never reported within 15 minutes counts as failed). The page waits for the restart by itself (`data-await-restart` in
  `js/matos.js`: it asks for itself and reloads once MatOS answers without the mark). Every screen is locked meanwhile and shows the steps, waits through
  the restart and loads into the new version ("The update screen" below); the new image names its version in the label `org.opencontainers.image.version`
  (`SelfUpdateService.VersionLabel`, set by `.github/workflows/build.yml`), kept in `Updates.Pending.ToVersion`.
  **Why a helper and not MatDock?** MatDock deploys compose stacks it holds; MatOS's own container is the person's compose project (or a plain `docker
  run`), whose file is on the host where neither MatOS nor MatDock can read it, and adopting it into MatDock would make MatDock able to stop the program that
  manages it, and a MatOS without MatDock (the first start, MatDock not answering) could not update at all. The helper needs nothing but Docker, works for a
  compose project and a `docker run` alike, and the new image carries the code that does it. The labels of compose stay on the container, so `docker
  compose up -d` later finds it as its own.
- **The database migrates itself** on the start of the new version, as on every start. **When a new version does not start**, the helper puts the old one
  back by itself (above). If even that fails (the helper says so in its log, with the two commands), by hand:
  `docker rm -f matos; docker rename matos-previous matos; docker start matos`, and the database copy in `/data/self-update/` back to `/data/matos.db`
  when the old version refuses the migrated database. If the old container is gone too, the old image is still there:
  `docker tag ghcr.io/real-ttx/matos:previous ghcr.io/real-ttx/matos:latest && docker compose up -d` (and `docker compose pull` later brings the new one back).
- **Automatic updates** (`UpdateSettings` in `system.json`, `AutoUpdateService`, `AutoUpdate.Run`): *off*, *apps and engines* or *everything, MatOS
  included*, in a window that opens at a time of day (03:00 by default, the clock of the container: UTC unless MatOS has a time zone) and stays open two
  hours (`UpdateWindow`: once per window, a window over midnight works). A job *Automatic updates* updates every installed app as *Update* does, the engines
  first in the order of `EngineIds.All`, then the apps; one that fails does not stop the others (the job fails at the end and names them). *Backup first*
  backs an app up only when one of its containers has a newer image (or the registry did not say), so a quiet night backs up nothing. With *everything*
  MatOS updates itself last (the helper above): it restarts **unattended**, only in that mode (the owner's choice of 2026-11-27, with *apps and engines* the
  recommended answer of the first start), and never into a version whose last try was put back
  (`SelfUpdateService.SkipUnattended`: *Update MatOS* by hand still tries it). Otherwise the job only looks for a newer MatOS.
  The first start asks once, on the screen of the engines (*Keep my apps up to date at night*, recommended; *Everything at night, MatOS too*; *Only when I click
  Update*); Settings, *Updates* changes it. A MatOS set up before the question has none (`Mode` null): off until the person chooses.

## The updates of this computer

The operating system of the machine Docker runs on is updated **through MatDock** (it can: a throwaway helper container asks the host's apt and hands an
upgrade to the host's systemd, MatDock's docs/UPDATE-MANAGEMENT.md sections 13 and 18). MatOS shows it in its own look and keeps the engine out of sight
(the owner, 2026-11-27: "MatDock kann das alles. Müssen das nur gut verstecken"). docs/ENGINES.md "MatDock" has the calls (`apiVersion` 7).

- **Settings, Updates, *This computer*** (`Core/Updates/HostUpdates.cs`: `HostUpdateService`, `HostUpdateState`): the system, the updates waiting (how
  many, how many for security, Docker's new version), the last check, a restart that is needed. *Check now* and *Install updates* are jobs (the log live);
  *Restart this computer…* is always there when MatOS can restart it ("Restart this computer" below) and waits for the computer on the page (`data-await-restart`). MatDock checks every six hours by
  itself; MatOS reads its answer every hour (`AutoUpdateService`) and on every visit of the page, and keeps it in `SystemConfig.Updates.Host`.
- **The mark**: an administrator sees the mark on Settings in the dock and a dot on Updates in the menu when security updates wait or the computer waits
  for a restart (`UpdateSettings.Notice`; a newer MatOS comes first). Only for a host MatOS can update: apt, MatDock answered, the check worked.
- **Installing** upgrades every package (`apt-get upgrade --with-new-pkgs`: a new kernel comes along, nothing is removed, configuration files are kept). When
  Docker is among them, Docker restarts and with it every container, MatDock and MatOS too: the upgrade runs on as a systemd unit of the host. MatOS keeps the
  unit's name, so the job (MatDock's operation is gone) and, after MatOS restarted, the page read its end from the host (`/host/updates/runs/{unit}`).
  While it runs, and while the computer restarts, every screen is locked and shows apt's steps ("The update screen" below).
- **At night** (the automatic updates, any mode but off): *Install its updates too* adds the computer after the apps and engines, before MatOS itself (and
  every node before it, "Every node" below); *Restart it when an update needs it* restarts it at the very end, but not in a night in which MatOS restarts on a
  new version (the helper would be cut off); a node restarts right after its own updates.
  Both are **off** until the owner chooses them: whether they become defaults (or a question of the first start) is the owner's decision, not made yet.
- **What MatOS cannot update**: a host without apt (Docker Desktop, Alpine, ...) is named with a sentence, no buttons; a host without systemd lets the start
  of an upgrade fail with the host's message. An older MatDock (an API before 7) shows a hint to update the engines.
- **Every node** (the owner, 2026-12-07: "OS updates etc. across all nodes"): all of the above works for each node too, through the same calls of MatDock
  with `?environment=<id>` (`MatDockClient.At`; `HostUpdateService` takes the node, null is this computer; `HostTarget` names it). **A state per node**:
  `SystemConfig.Updates.Nodes` by the node's id (`UpdateSettings.HostOf`/`SetHost`), beside `Updates.Host`, which stays this computer's, so a setting from
  before reads as it did and every node starts as *Not checked yet*; a node MatDock does not list any more is forgotten (`ReadNodesAsync`). **A node that is
  offline is not asked** (`HostReach.Offline`, MatDock's status from `NodeService` as the Task Manager and the home screen do): it keeps its last answer and
  says *Offline* (`UpdateBadges.Offline`), no buttons. MatOS reads every node every hour (`AutoUpdateService`, `Updates.NodesReadAt`) and on every visit of
  the page, one after the other (the engine clients share the request). **Settings, Updates** has a block per node after *This computer*, by name
  (`Shared/_HostBlock`, `Support/HostBlock`; `upd-node-<id>`, `data-node-updates`, `data-node-name`; this computer keeps `upd-host`, `data-host-updates`):
  the same facts, *Install updates*, its own *Check now*, *Restart &lt;node&gt;…*; the page of a node (`Settings/Node`) shows the same block, open, and posts
  to itself. Its jobs are *Update the node &lt;name&gt;* and *Check the node &lt;name&gt; for updates* (`HostUpdateService.InstallTitleOf`, `CheckTitleOf`: the
  audit entry of a queued job names the node). **Update all** and the night take the nodes after the apps and before this computer ("Settings, Updates"). **At
  night** the nodes follow the same choice as this computer (*Install its updates too*, *Restart … when an update needs it*): each node that is online is
  checked and updated (`UpdateAll.UpdateNodeAsync`), a node that fails or is offline does not stop the others (a failure is named in the summary, offline is
  said in the log), and with the restart chosen a node restarts right after its updates when they need it (MatOS stays, so no wait for the end of the night).
  **A node's update or restart never locks the update screen**: the screen locks because MatOS itself may go away, and a node takes only its own apps.

### Restart this computer

An administrator restarts the computer from MatOS whenever MatOS can (the owner, 2026-12-03: "Kann man auch ein 'Reboot' des Hosts einbauen?"), not only
when an update asks for it: **Settings, Updates** in the block of this computer, and **the menu of MatOS** in the status bar of the home screen (*Restart this
computer…*, like *Restart…* in the menu of a Mac; a window of the home screen's own look, `#os-restart` in `_Launcher`, `js/os.js`, `POST /api/host/restart`).
- **When** (`Core/Updates/HostRestart.cs`, `HostRestartRules`, pure, `HostRestartTests`): offered while MatDock answers about this host (`Reach` ok and
  `Supported`; MatDock's `POST /host/reboot`, `apiVersion` 7). Refused while the updates of this computer are installed (an upgrade that runs, or a job
  *Update this computer* that waits or runs; MatDock answers 409 then too) and while it restarts already. While tasks wait or run it **asks first and names
  them** (they stop and count as interrupted; the first start resumes its own); *Restart anyway* sends back the tasks it showed (`seen`, their ids) and
  restarts regardless of them, but a task that started since is asked about again. Once MatDock took the order, it is seen through: the page closed in the
  middle does not cancel it, the audit log has it either way.
- **The question** is the one sentence of both places (`HostRestartRules.Confirm`): everything stops for a few minutes and starts again by itself, and
  somebody using an app loses what they have not saved.
- **Then** the update screen locks every page through the restart (`HostUpdateState.RestartRequestedAt`/`Restarting`, *Restarting this computer*: Restart,
  Back) and unlocks when the computer is back; the home screen asks at once (`mv-update-check`). `HostRestartService` writes `host.restart` to the audit log
  (and why it was refused or failed).
- **Never in Development** (`MatOS__SimulateHostRestart`, always on there: the dev stack's MatDock is the real one of the PC): MatDock is not asked;
  `HostRestartSimulation` lets what MatOS reads about the host say "restarts in a few seconds", then "away", then MatDock's real answer again, so the screen
  runs through a restart. Both places carry `data-simulated` and say so; the browser checks refuse to press Restart without it (`MATOS_E2E_ONLY=restart`).
- **A node** restarts the same way (*Restart &lt;node&gt;…* in its block on Settings, Updates and on the page of the node; `POST /host/reboot?environment=<id>`,
  `POST /api/host/restart` with `node=<id>`; MCP has no restart tool): the same rules (`HostRestartRules.Decide` with its `HostTarget`, the words name the
  node; an offline node is not offered); the tasks named first are those of its apps and those of no app (Update all, the night: `HostRestartRules.Touches`),
  and the question names the apps that stop and says that MatOS goes on (`HostRestartRules.ConfirmFor`). Nothing locks: its block says *Restarting* and reads
  itself again until it is back. The audit log has `node.restart` with the node's name. The simulation in Development is per node
  (`HostRestartSimulation.Start(now, node)`): a node's simulated restart never touches this computer's.

## The update screen

While MatOS updates itself, the updates of this computer are installed, or the computer restarts, **the screen is locked** for every signed-in person in every
open tab, and shows the update (the owner, 2026-11-30: "Wenn man OS Updates macht, also Host oder MatOS, möchte ich dass der Bildschirm gesperrt wird und ich
quasi das Update sehe"). The updates of apps and engines do not lock it: they are not the system. Nor do the updates and the restart of a node: MatOS stays
(their jobs have titles of their own, their part of the night and of Update all is `AutoUpdate.NodeSection`, and the screen reads only `Updates.Host`).

- **When** (`Core/Updates/UpdateScreen.cs`, pure, `UpdateScreenTests`): *Update MatOS* from its start (queued: "Waiting for the tasks before it"); an
  update of MatOS that is pending (`Updates.Pending`: the helper restarts MatOS); *Update this computer*, and an upgrade that runs on the host without a job
  of this MatOS (`HostUpdateState.Installing`: the night, or MatOS restarted with Docker); a restart of the computer (`HostUpdateState.Restarting`). The night
  (*Automatic updates*) locks for MatOS only when there is something to install (a newer version was known, or the download found one) and for the
  computer once its upgrade runs; its log is read from its part (`AutoUpdate.SelfSection`, `HostSection`). *Check now* never locks.
- **What it shows**: what is updated (*Updating MatOS to 1.4.7*, the version from the label `org.opencontainers.image.version` of the new image, which the build
  sets; *Updating this computer (12 updates)*; *Restarting this computer*), a bar, the steps and the current one in plain words, all from what really happened:
  MatOS: *Download* (Docker's lines `<layer>: Pull complete` counted: "3 of 8 parts"), *Back up* (the copy of the database, the backup of the data), *Restart*
  (the helper), *Check* (the new process waits for the helper's report: a process that started after the update began is the new one). The lines are named once,
  in `SelfUpdateService` (`DownloadLine`, `KeptLine`, ...). The computer: apt's output as MatDock passes it on, *Prepare* (the lists), *Download* (`Get:n` of
  the summary's `n upgraded, m newly installed`), *Install* (`Unpacking <package>`), *Set up* (`Setting up <package>`), *Finish*. A restart has no value: the
  bar moves without one.
- **How the pages learn of it**: `GET /api/updates/screen` (any signed-in person; `UpdateScreenService`, the answer shared for two seconds by every request in
  `UpdateScreenCache`, MatDock asked about the host at most every five seconds) answers `{ version, active, kind, title, step, percent, steps, note, ended }`.
  `js/update-screen.js` asks every 15 seconds, every 2 while an update runs, when the tab is seen again, and when a page loads in one of its windows (the
  message `mv-update-check` of `js/window-mode.js`: an update may just have been started there); starting an update clears the shared answer
  (`UpdateScreenCache.Invalidate`), so the screen locks at once. It runs on the home screen (`_Launcher`) and on
  every page of the toolkit outside it (`_Layout`); a page in a window draws none, the home screen behind it covers its windows too.
- **The lock** is a modal `<dialog>` (`Pages/Shared/_UpdateScreen.cshtml`): nothing underneath can be clicked or typed into, Escape does not close it (and a
  dialog the browser closes anyway opens again). On the home screen it is the shell's own look (`os-update` in `css/os.css`: a glass card over the blurred
  wallpaper); elsewhere the toolkit's dialog and meter (`mv-update` in `css/matos.css`).
- **A restart in the middle**: MatOS restarting itself, Docker restarting with the updates, the whole computer restarting. The page remembers what it watched
  (`sessionStorage`), keeps asking while nobody answers and says it waits ("MatOS is restarting. Waiting for the new version to answer"). When MatOS answers
  again the screen goes on from what it says; a session that did not survive goes to the sign-in.
- **Stuck** (`js/update-screen.js`, after a colleague's MatOS stayed locked until the VM was restarted, though the update had ended): the screen never waits
  for ever. Nothing changes for 20 minutes (the same title, step and progress), or MatOS does not answer for longer than its way back takes (10 minutes after its
  own update, 15 with the updates of this computer: Docker restarts, 20 for a restart of the computer): it says so (*This takes longer than it should*, or
  *MatOS does not answer*: the update has probably ended and only the way back is missing), with *Reload*, *Close* and, while MatOS answers, Settings, Updates.
  It keeps asking: a step that moves again, or an end, takes over. *Close* (or Escape) leaves that state closed until something changes. `data-us-stuck-ms`
  on the dialog sets one time for all (tests).
- **The end**: `ended` is the newest end of the last 15 minutes (the helper's report `Updates.Last`, a job that ended, the host's run, the computer back);
  only a page that watched an update of that kind tells it. A success says so and unlocks by itself (a new MatOS: the page loads again, into it; the home
  screen brings its windows back). A failure (the job's reason, *MatOS was put back* with the helper's message) stays until *Close* and offers *Show what
  happened* to an administrator: the job's log, or Settings, Updates with the helper's log; on the home screen in a window.
- **Checked** with simulated updates: in Development `POST /api/updates/screen/simulate?kind=matos|host|apps|all&fail=1&delay=<ms>` queues a job with the title and the
  log lines of the real one that installs nothing (`tests/e2e/run.js`, `MATOS_E2E_ONLY=updates`).

## The updates of the apps

The owner, 2026-11-30: "Die Updates sollten besser funktionieren und besser integriert sein. Ich möchte auch Forcen einen Update Checks der Apps und die dann auch
Updaten können". Settings, *Updates* is the one place for every update: MatOS itself, this computer, and **the apps and engines** (`Core/Updates/AppUpdates.cs`, pure,
`AppUpdateTests`; `AppUpdateService`).

- **Built here** (owner, 2026-12-07: an app of the App Builder showed a warning of its updates, "makes no sense"): an app whose image is only on this machine (the
  App Builder's, a local build: `AppService.LocalOnly`) is never looked for in a registry. Its state is *Built here* (`AppUpdateRules.BuiltHere`,
  `AppUpdateState.BuiltHere`): no warning, nothing waits, so neither *Update all*, the night nor a notification takes it; the App Builder brings its versions. A state kept
  before this rule is put right where the states are read (`AppUpdateService.KeepBuiltHereAsync`: Settings, Updates and the notifications). `BuiltHereUpdateTests`.
- **Looking** (`AppUpdateService.CheckAsync`): MatDock owns the stacks and checks the registries (its update overview, docs/ENGINES.md "MatDock"): MatOS starts
  `POST /updates/check` (apiVersion 12: `?stacks=` with the stacks of MatOS only, not every compose project of the host) and reads `GET /updates`: per stack the
  services with a newer image (`kind: digest`, a moved tag) or a newer version its rule takes, the error of the look, and (apiVersion 12) every image with its digests and
  a `note` why it could not be compared. An app MatDock does not run (the local engine), or every app when MatDock does not answer, is looked at by MatOS itself: each
  container's image against its registry (`SelfUpdateService.CheckContainerAsync`, `RegistryClient`; an app of a node only through MatDock). **A newer catalog entry**
  that names another image for a service (`postgres:17` → `postgres:18`) is an update MatDock cannot know: the images of the catalog's compose against those of the
  deployed stack (`AppUpdateRules.ImagesOf`, `DefinitionChanges`; not for a stack the person changed in the engine, the update keeps their version). So is a container
  that runs an older image than its tag has on this machine (a newer one was downloaded and never started: the registry says nothing new, MatDock's look misses it;
  `AppUpdateRules.Downloaded`). Every problem
  is said in plain words (`AppUpdateRules.Plain`: the registry did not answer, a private image, a rate limit, an unknown tag, an image built on this machine); before,
  an app whose registry did not answer looked up to date.
- **What is kept** (`SystemConfig.Updates.Apps`, by the id of the app): when it was looked for, by whom, the items (service, current, target, kind), the problems, and how
  the last update ended. MatDock keeps its look in memory only; MatOS's copy survives its restarts. A removed app is forgotten.
- **When**: *Check now* on Settings, Updates (all) and on the app's page (that app), both jobs; every six hours by itself (`AutoUpdateService`, for the marks); and the
  night looks first before it installs.
- **Updating** (`AppUpdateService.UpdateManyAsync`): one app (*Update* on its page or on its row of Settings, Updates, `AppJobs.Update`, any installed app:
  `AppUpdateRules.Request`), the chosen ones (*Update selected*) or the apps part of *Update all* ("Settings, Updates" above) as one job, one after the other (the engines first), each as `AppService.RunUpdateAsync` does it (a backup first when it has something new), one that fails does not
  stop the others, the outcome is kept per app. Settings, Updates follows the job: *Updating 3 apps: 1 of 3 done*, a meter, the app now (`AppUpdateRules.Progress`
  reads the job's log: `Apps to update: n.` and `--- <name>` per app). An app's update never locks the screen (that is for MatOS and this computer, "The update screen").
- **Never half updated** (fixed 2026-11-30): a newer catalog entry used to be written to MatDock (or the local files) before the pull; when the pull or the start
  failed the engine kept the new definition beside the old containers, MatOS took that for a stack the person had changed and never applied a newer entry again. Now
  MatDock's `update` action brings a new definition (pull, `up -d`, and by its rule the health check that puts the old images back) instead of a bare pull and
  redeploy, and when it fails the old definition goes back and runs (`MatDockEngine.UpdateAsync`, `LocalComposeEngine.UpdateAsync`); the job says "put back".
- **What the night does with each app** (`AppUpdatePolicy`, `SystemConfig.Updates.AppPolicies`, on the app's page and in its details on Settings, Updates): *as the automatic updates say* (installed at night
  when they are on, else only told), *install automatically*, *only tell me*, *off* (not looked for, not told; *Update* still works). The night (`AutoUpdate.Run`)
  looks at every app first and installs those set to install that have something new or whose look was unsure (`AppUpdateRules.NightApps`); the night runs when an
  app is set to install by itself although the automatic updates are off (`AppUpdateRules.NightRuns`). Its summary names the apps that wait for a click.
- **Told**: a mark on Settings (`UpdateSettings.Notice`: "updates of 3 apps", after a newer MatOS and the computer), a dot of the accent on the app's icon on an
  administrator's home screen (`IndexModel.UpdatesWaiting`, `os-appupdate`), the app's page (*Updates*: what changes, when looked, the last update, *Update now*,
  *Check now*, its choice), and one notification (`NotificationWatcher`, kind `update.available`, raised again only when what waits changes: `AppUpdateRules.WaitingKey`).

## The first start

MatOS is for people who cannot use Docker: the release compose file has only MatOS, and everything else comes from **one continuous assistant**
in the browser (the owner's choice of 2026-11-26). It replaced the old path (`/Setup` for the account, then the five steps of the wizard, then a list of jobs).

| Step | Page | What happens |
|---|---|---|
| 1. Welcome | `/Setup` | A browser that came as `localhost` goes on at `127.0.0.1` first (`SetupFlow.LoopbackOf`, before the account cookie exists: Docker Desktop may stop answering `localhost` once MatOS joined its network). The check of Docker in plain words (`Core/Setup/DockerAdvice.cs`): "This computer is ready", or what is wrong and the one line that fixes it (the socket line of the compose file when the socket is missing, the socket of rootless Docker or Podman when the path is an empty folder, `label=disable` for SELinux, starting Docker). |
| 2. Your account | `/Setup` | Name, e-mail (the user name), password twice, "Show the password". The password follows MatIdentity's rules (`AccountRules`: 8 to 128 characters, not one of the passwords tried first, not the e-mail), so MatIdentity takes it later. Creates the administrator and signs them in. |
| 3. Engines | `/Setup/Engines` | Fixed rows, nothing to tick: MatDock, MatIdentity, MatSMTP and MatAi, the AI of the apps, in plain words (`SetupPlan.EngineLabel`, `EngineDoes`; *There already* for an installed one); a note that the web addresses and, when the internet address changes, the address updater follow from the next screen. Under it the one question of the updates (*Keep my apps up to date at night*, recommended, "How MatOS updates itself"), stored on *Next*. Without Docker the check says why and *Next* waits. *Next* queues MatDock, MatSMTP and MatAi (`SetupService.BeginAsync`, phase 1). No *Back*: the account exists. |
| 4. How do you reach your apps? | `/Setup/Choose` | Three cards of one form, all on the dot of this step (`data-ob-dot`). **(a) The tree**: a **free address** (recommended; the name only, the test reserves it), **my own domain** (the domain and `_DnsProviderChoice`: the provider as radios, Netcup, Cloudflare, Hetzner, or *I create the records myself*; for a provider its account, the zone and the question whether the connection has a fixed IP address, "Domain and DNS"; by hand the records to create, `SetupPlan.RecordsFor`: `A` for `matos.<domain>` and `*.<domain>`, `AAAA` optional, `CNAME` when a host name is given, filled with the address MatOS Services saw through `/api/setup/ip`; the same records, with the fixed IP, show for a provider and a fixed IP, since no Matddns writes them then; a fixed IP and records by hand carry a CGNAT/DS-Lite note), **only here at home**. The engines follow from the answers (`SetupPlan.EnginesFor`: always MatDock, Matcad, MatIdentity, MatSMTP and MatAi, Matcad also at home where it publishes the ports of the apps; Matddns only for an own domain with a DNS provider and an internet address that changes or may change). Records by hand and a fixed IP are reached only through the router (`SetupPlan.Normalize`: nothing points their records at the tunnel); *Advanced* offers how an own domain is reached from outside (*MatOS takes care of it* or *Only through my router*, "Reached from anywhere") only for a provider and a changing IP, and the address of this machine (prefilled from the browser; opened as `localhost` it is asked for in *Only here at home* instead). **(b) The certificates**: an own domain with a provider chooses one certificate for all apps (recommended, the wildcard route) or one each (`SystemConfig.Certificates`, `ProxyPublisher.WantsWildcard`); by hand every app gets its own; a free address gets one through the DNS challenge of MatOS Services ("The free address"); at home plain http. **(c) The test** (`POST /api/setup/test`, `SetupService.TestAsync`, rows `SetupTest`): the ports 80 and 443 here (required: a container that holds them is named), MatOS Services and the free name (required; the panel of the free address first asks for the Mattiverse account, `_CloudLink`, "The Mattiverse account";
the name is **reserved** here in the account, `HostedAddressService.ReserveAsync`, and an earlier name of the same unfinished run is given back; *Set up the rest* with another way gives a name only reserved back, `SetupService.ContinueAsync`), the domain exists (its name servers, `DnsCheck`; only "does not exist" fails), the DNS account of a provider (required: Matcad's `POST /providers/test` through
`DnsAccountCheck`, the fields of the form with the stored secrets where one is left empty; a refusal that clearly says the credentials are wrong fails with the
provider's reason, any other refusal (the provider away for a moment, which Matcad reports as a refusal too) is a warning with its reason that does not keep the
person; skipped while Matcad is not installed yet or the provider has no test; an answer kept two minutes, a refusal 30 seconds; the account is a login at the
provider, so the card asks for it (`testAccount`) only when it is shown, a field of the account is left, the provider is picked or the test is run again, never
while a secret is typed: the other runs show the answer kept for the account), the records by hand (advisory) and the ports from outside (advisory; one check of MatOS Services in five minutes, shared with `/api/setup/ip`; before Matcad nothing answers there). It runs when its card is shown and after a change, one request at a time; *Set up the rest* stays enabled, the failed required rows are said beside it, and the server tests again. One line under the dots says how far MatDock, MatSMTP and MatAi are (`/api/setup/progress` every 5 seconds; a failed one links to the progress screen). |
| 5. Progress | `/Setup/Progress` | One line per step in plain words, live, an overall bar and an estimate; a failed line has *Try again* and *Show details* (its job log), and *Try all again* retries every failed line in the order of the plan (both take a local `returnUrl`, so a screen that waits for a line comes back to itself); at the end "Your MatOS is ready", whether the apps can be reached from the internet (the last line checks it, "Reached from anywhere"; `_Reach` with *Check again*) and the address MatOS is opened at from anywhere (`SetupPlan.SelfUrl`, with a copy button). In every phase the button to the next screen, *Next: your sign-in* (`/Setup/Account`, or *Next: mail* `/Setup/Mail` when the run has no sign-in line; a build without those screens leads to the home screen instead, never to a page that is not there), with "You can go on, it keeps working.": nothing goes on by itself. A screen reader hears every line that ends (a polite live region); when MatOS does not answer a few rounds in a row, or the session ended, the card says so (and offers `127.0.0.1` when the browser came as `localhost`). |
| 6. Your account in MatIdentity | `/Setup/Account` | Only with MatIdentity (else it goes on to the mail). Waits for the line "signin", says how the hand-over ended and offers *Test the sign-in* once the self check is over (below). |
| 7. Notifications / mail | `/Setup/Mail` | Waits for MatSMTP, shows its state and accounts, checks the account, keeps where MatOS writes to you. *Finish* or *Later* end the assistant at `/?start=1` (`SetupFlow.DesktopUrl`, the same origin: `127.0.0.1` since Welcome). |
| 8. Getting started | `/?start=1`, then `/Start` in a window | The home screen opens the list *Getting started* in a window (`js/os.js`) and drops the query. The tour does not start by itself on this visit: its row (`/?tour=1`) starts it. |
| 9. The tour | `/` | Four coach marks on the first visit of the home screen: the dock, the store, windows, the settings (a user: the dock, windows, the account). |

- **Set up the rest** (`Core/Setup/SetupService.ContinueAsync`) first settles the way to the apps: the free name the test reserved is **used now**
  (`HostedAddressService.UseAsync`: the base domain, no DNS account, the tunnel starts; a name not reserved yet is reserved first); a name taken meanwhile or a
  service that cannot be reached keeps the person on step 4 with the message. An own domain stores its DNS account (records by hand: none, so no line writes
  records), where its records point, the route policy and the certificates. Then it keeps what the wizard keeps (the address of this machine, the engines, `WizardCompleted`) and queues
  **one job per line** (`SetupPlan.Steps`): the engines that are missing in the order of `EngineIds.All` (prepared like the store does:
  `AppService.PrepareInstallAsync` and `JobKind.Install`), engines that were there already are connected
  (`ConnectEngines`), the sign-in of the person when MatIdentity is part of it (`AppJobs.HandOverOwner`, below), the records of an own domain with a DNS account (`AppJobs.DomainRecords`, its line names where they point), the free address
  (`AppJobs.FreeAddress`: the tunnel is up), with an address on the internet and Matcad the check of the reachability (`AppJobs.CheckReach`), and last, for
  every way, the self check (`SetupPlan.SelfCheckKey`, `AppJobs.CheckSelf`: MatOS answers where the person opens it). The lines and their jobs are `SystemConfig.Setup` (`SetupRun`). An engine that is there already counts as chosen.
  The first-apps picker is gone: the store has every app once MatOS is set up.
- **MatAi comes with the first start as an engine** (the owner, 2026-12-01; from 2026-11-29 it came as an app of the store, `app:matai`): the line
  `engine:matai` of phase 1, after MatDock and MatSMTP (`SetupPlan.FirstEngines`), and one of the engines of every way (`SetupPlan.EnginesFor`). The
  connection of the engines gives it its sign-in and its address, and from then on the broker binds every app that consumes `ai.openai` to it. It asks
  nothing in the first start: the AI account (OpenAI, Anthropic, an Ollama) is added in MatAi later. A run an older MatOS stored keeps its line `app:matai`
  (kind `SetupPlan.AppKind`, it needs MatDock only, its *Try again* reinstalls it): phase 2 adds no `engine:matai` beside it (`SetupPlan.Steps`). The
  release of 2026-11-29 queued that line while the entry was a `preview`; such a failed line is still left out while the catalog has the entry as one
  (`SetupPlan.Shown`, `SetupPlan.CanStart`).
- **Two phases.** `SetupService.BeginAsync` (phase 1) queues MatDock, MatSMTP and MatAi first (`SetupPlan.FirstSteps`), so their downloads run while the person
  still answers (leaving `/Setup/Engines`; `/Setup/Choose` calls it too when it was skipped); `ContinueAsync` (phase 2) checks the answers, sets the way and
  queues the rest. One lock covers both and *Try again*, so a double submit or a second tab starts no second run. Only phase 2 sets `WizardCompleted`:
  a problem with the answers (a name taken meanwhile) leaves the run in phase 1, and `/Setup/Choose` and the *Setup* widget stay on the choices until the
  way is confirmed (`SetupPlan.Continued`). Every screen of it and the *Setup* widget go where the run stands (`Core/Setup/SetupFlow.NextPage`:
  no run the engines, phase 1 the choices, phase 2 the progress screen, a MatOS set up before the runs the home screen), so nothing starts installs beside it. What was queued is stored even when a later line could not be (no line is queued twice on a resubmit).
- **Every line names the lines it runs on** (`SetupRunStep.Needs`, `SetupPlan.NeedsOf`, only the keys of the run): its job is queued behind their jobs and
  `AppJobs.Gated` refuses to run while one of them still waits or runs (it fails, and an install's app is marked failed, so nothing stays "installing"); a
  need that is over, done or failed, lets it run. *Try again* of a line takes the lines that follow from it (`SetupPlan.Dependents`, the closure) off the
  queue first and queues them, and the failed ones among them, behind its new job. A line that failed because a line it needs failed says so
  (`SetupProgress.NeedFailed`), and its *Try again* tries the first failed lines it needs instead (`SetupPlan.FailedNeeds`): it follows behind them as one of
  their failed dependents, so the screens of the sign-in and the mail never offer a *Try again* that cannot work. A waiting line says what it waits for.
- **The direct way of a free address** is offered only with `MatOS__ServicesDirectAvailable` (`HostedAddressService.DirectAvailable`); until then a free
  address stays in the tunnel, and Settings, Address does not switch to direct.
- **The progress screen** asks `GET /api/setup/progress` (administrators) every two seconds and exchanges only what changed (`SetupProgress.Of`: waiting,
  working, done, failed; the percent and the estimate come from what a step usually takes). A failure is said in plain words with what to do
  (`SetupProgress.Plain`: a restart, Docker did not answer, a program that is not available for download, no internet, a busy download service, which port of
  this computer is taken, it did not start in time; the free address has its own words); the technical rest is in the details. *Try again* queues the line
  once more (`SetupService.RetryAsync`, an install the way the store's *Try again* does it) and keeps the line.
- **Your account in MatIdentity** (`/Setup/Account`) waits for the line "signin" (`?key=signin`) and says how the hand-over ended (`SystemConfig.HandOver`:
  created, linked to a person MatIdentity knew, who is made an administrator there, or a lost password). *Test the sign-in* goes through MatIdentity in a
  tab of its own (`prompt=login`) and back to the page, which compares `sub` with the account and signs the external cookie out: no session, no change of
  the role. It is offered once the self check is over (`AccountView.CanTest`); a failed self check is named with its reason and its *Try again* on the
  page (`AccountView.FailedSelfCheck`), and the test is offered anyway (it asks MatIdentity first). **Notifications / mail** (`/Setup/Mail`) waits for MatSMTP and shows what it
  says (`MailSetup`: its platform state `accounts` and `accountsHealth`, the check `testAccount` when its definition has it, `/api/setup/mail`), and keeps
  where MatOS writes to its administrator (`SystemConfig.AdminEmail`); *Later* leaves it for the list *Getting started*. Both end on the home screen.
- **Matcad at home, too.** Every app is reached through Matcad (its port routes without a domain, "Domain and DNS"), so `SetupPlan.EnginesFor` always has it
  and its ports 80 and 443 here are a required row of the test (the holder named, with what to do). MatOS itself is routed through Matcad only under a base
  domain (`ProxyPublisher`): at home it keeps its own port.
- **Matddns only for an own domain with a provider and an internet address that changes or may change.** Records by hand and a fixed IP get no automatic
  records and no tunnel (only Matddns writes records, and the tunnel needs it): the assistant shows the records to create (`SetupPlan.RecordsFor`) and keeps
  the route direct (`RoutePolicy` direct; behind CGNAT or DS-Lite the person answers *I'm not sure* to get the tunnel). This is a step back from the wizard,
  where Matddns also writes the records for a fixed IP.
- **The self check** (the last line, `AppJobs.CheckSelf`) asks `/healthz` at `matos.<domain>` over HTTPS with the certificate checked, a few times (the
  certificate may still be on its way). An own domain that this computer cannot reach through its own router (no hairpin) passes when MatOS Services sees
  Matcad on 443 from outside. At home, where MatOS is not behind Matcad, it checks that Matcad's proxy answers on the shared network and that MatOS answers at
  the address of this computer (or says where to open it): a deviation from "through Matcad", on purpose.
- **Getting started** (`/Start`, `Core/Setup/GettingStarted.cs`) is the end of the assistant: a list of the toolkit (`mat-itemlist--tasks`) whose rows tick
  themselves off (`GettingStartedService`, the questions to the engines kept a minute and dropped when a backup plan is saved or a person created; the
  page looks again every 30 seconds): an app installed (not an engine), a person invited (more MatOS accounts than at `ContinueAsync`,
  `GettingStartedState.UsersAtStart`, or more people in MatIdentity than the baseline `PeopleAtStart`: written by `OwnerHandover`, or without a hand-over by the
  first look at the list; a hand-over after that keeps it and adds only the owner it created, `GettingStarted.BaselineAfterHandover`), the mail (while it is
  not checked, also after *Later*; a page of the first start, so a tab of its own), the sign-in tested (only with MatIdentity), a backup plan (with a target: *Back up all apps every night* in one click, "Backup plans"), the tour.
  It belongs only to a run of this assistant (`GettingStarted.Belongs`: `SetupRun.ContinuedAt`, `WizardCompleted`), so a MatOS set up before never shows it.
  Once the run is over without a failed line the *Setup* widget opens it in a window ("Getting started", *n of m done*) while it is not hidden
  (`GettingStarted.ShowFor`); *Hide this list* (`ClosedAt`) takes the widget away, and *Settings, General* keeps the way back to the page (*Open the list*),
  which has *Show it again*. `/?start=1` opens it only on an administrator's home screen (`data-os-admin`).
- **A window opens a window.** A link with `data-window` in a page inside a window (`js/window-mode.js`) does not navigate: it posts `{ type: 'mv-open', url,
  title }` to the home screen on its own origin, and `js/os.js` opens it beside the first only from that origin, from a frame of one of its windows, and for a
  path of this MatOS (never `//host` or `/\host`, the rule of an address with a window in it).
- **It goes on by itself.** The *Setup* widget of the home screen (an administrator's, a plain link: the first start takes the whole tab) leads to the engines
  while there is no run, to the choices ("Not finished") until the way to the apps is confirmed, back to the progress screen while it works or a line failed, and once all is done to the list *Getting started* (in a window) while that is shown. A restart of MatOS in the middle (the worker
  marks waiting and running jobs failed) queues the interrupted lines again in the order of the plan (`SetupService.ResumeAsync`, from `JobRunnerService`).
- **The same sign-in afterwards.** MatIdentity seeds only its own `admin` with a generated password, and once it is connected MatOS's sign-in page goes
  there: the person who created the account would stand before a sign-in without an account. So the first start keeps the e-mail and the password (protected,
  `SystemConfig.Owner` and the secret `owner`) until MatIdentity signs people in to MatOS; then `OwnerHandover` (called by `AppService` right after
  `IdentityLink.ConnectSelfAsync`) creates the person through SCIM (an administrator, the same e-mail and password, no change asked), links the local account
  (`ExternalSubject`) and forgets the password. A person with that user name or e-mail in MatIdentity already is only linked. A failure is a warning in the
  job's log and is tried again with the next `ConnectEngines`; so that it cannot go unnoticed, the first start has a line of its own for it ("Your sign-in for
  all apps", `AppJobs.HandOverOwner`: asks MatIdentity a few times and fails with the reason when it still does not know the person). While the person waits,
  the sign-in page does not go to MatIdentity by itself (it shows MatOS's own form and *Sign in with MatIdentity*, `?via=identity`). A new password chosen
  before (Account, Password) goes along and must follow `AccountRules` too. Without MatIdentity the password is forgotten at once. The last screen says it in
  one sentence.
- **The tour** is `User.HomeTourSeenAt` (null: due; the accounts that existed before the column have seen it). `Pages/Index.cshtml` draws the marks, the layout
  loads js/onboarding.js and css/onboarding.css only then, and `POST /api/home/tour` records it (Next to the end, Skip or Escape). `/?tour=1` shows it again.
  The test account of the development stack has seen it, so the browser checks are not in its way.
- **The look** is MatOS OS (`Pages/Shared/_Onboarding.cshtml`): the wallpaper *Orbit*, a card of glass, the planet of the logo slowly floating, one step at a
  time with a dot per screen (Welcome, the account, the engines, the way to the apps, setting up, the sign-in, mail); the toolkit's controls inside the card. Its classes are `ob-*` in `css/onboarding.css` (tokens only: `--os-*` and
  `--mat-*`, `WebUiTests`), its behaviour `js/onboarding.js`; every animation stops with `prefers-reduced-motion`. The pages are `data-top-level` (opened in a
  window of the home screen they take the whole tab).
- **Later:** *Setup assistant* in the menus (the menu of MatOS, the classic menu, the settings and their tabs) is `/Setup/Resume` (`SetupFlow.ResumeTarget`): the screen the
  first start stands at, after the end its progress screen with every line and *Try again*, and from there the account in MatIdentity and the mail again; *Getting
  started* for a MatOS set up before the runs. The domain, the DNS account and the address of this machine are changed in *Settings, General*, a missing engine is
  installed from *Settings, Engines*. The old wizard (`/Wizard`, from before the first start of today: the addresses, the engines, the DNS account) is gone
  (owner, 2026-12-07: the menu started "something outdated"); an old link leads to `/Setup/Resume`.
- **The account skipped or failed:** without the line *signin* done, the person is not in MatIdentity: MatOS lets them in only through its own form
  (`/Account/Login?local=1`), the apps of the one sign-in not at all. *Try again* on `/Setup/Account` hands the account over again while MatOS still keeps the password
  of the first start; otherwise the person adds themselves in *People* with the same e-mail, as an administrator.
  `/Setup/Choose` goes to the progress screen once the way is confirmed, and to the home screen on a MatOS set up with the wizard (its progress screen while it has lines to finish).

## Domain and DNS

The wizard asks **once** for the domain of the apps and the account of the DNS provider (Cloudflare, Hetzner, Netcup: the providers that both Matcad and
Matddns support). The credentials are stored protected (Data Protection) and handed to both engines:

- **Matcad** gets the provider and a wildcard route `*.domain` with it: one certificate through the DNS challenge, no open port 80 needed (`ProxyPublisher`: the base
  domain, the provider, the wildcard route and MatOS's own route `matos.domain`). Every app gets a route `app.domain` served from that certificate: a binding
  of `web.route` the broker makes for every app with a web page (Matcad is the provider; the app gets `MAT_PUBLIC_URL`, MatOS keeps it as the app's public address).
  An older Matcad without the bindings gets the routes the old way. Without a DNS account only the single routes exist (HTTP challenge).
- **Matddns** gets one source, a domain group `MatOS` with a record for every app that has a route (and `matos.domain`) and a rule per record that ties it to
  that source (`DnsPublisher`, after the bindings). Every record carries `recordName` and `domain` (the zone): Matddns guesses the zone from the last two labels
  otherwise. Netcup is Matddns's kind `Netcup` (the CCP API) with `netcup: {customerNumber, apiKey, apiPassword, allowDynamic}`, the same three fields Matcad
  gets as `customer_number`, `api_key`, `api_password`. The records are not a capability: the account, the zone and the list belong to MatOS's domain, and a
  record gives an app nothing. **The zone** is the one stored with the account, else the base domain itself (`DnsPublisher.ZoneFor`, as it always was: an
  install that never stored one keeps its records where they are). A new setup, or an account saved anew in Settings, General (another provider, new credentials,
  another domain), stores it: the one entered, else the registered domain (`DnsPublisher.ZoneToStore`, `DnsCheck.Registered`): for `home.example.com` the records
  `files.home` go into the zone `example.com`, and the form shows it so it can be corrected; only a subdomain with a zone of its own at the provider needs another.
  **The list** holds every app with a public address unless it is being removed (`DnsPublisher.KeepsRecord`: the app of an uninstall, `Removing`): an app that is
  only for a moment not Installed (Installing during a restore in place, Failed after an interrupted job or a failed uninstall) keeps its record, which Matddns
  would otherwise delete at the provider (Matddns also waits an hour before it deletes a record that left the list).

**The DNS account is tested before it is used** (`DnsAccountCheck`): when Matcad is installed and answers, its `POST /providers/test` logs in at the provider
(Netcup, Cloudflare) without touching a record. The test of the first start has a row for it that keeps the person only when the reason clearly says the
credentials are wrong (`DnsAccountCheck.SaysWrong`; else a warning), and Settings, General saves an account the provider refused all the same and says so at
once, with the reason (the provider may only be away for a moment). Without Matcad, or for a provider without a test (Hetzner), nothing is refused.

**Netcup** publishes a change of its zone only every 10 to 20 minutes. MatOS skips Matcad's own setup wizard, so `ProxyPublisher` sets what the wizard would:
the waits of the DNS challenge in Matcad's settings (`acmePropagationDelaySeconds` 600, `acmePropagationTimeoutSeconds` 900 for Netcup,
`DnsProvider.Propagation`; Caddy's default for the others), only when they differ and never shorter than what a person set (docs/ENGINES.md "Matcad"). The
first wildcard certificate takes up to 20 minutes then; the forms say so, and that the zone's TTL should be 300 seconds in Netcup's CCP (`DnsProvider.Note`;
Netcup's default is a day, so a new internet address would reach visitors a day late; Matddns reports the TTL and a notification warns above an hour).

**Read back.** After writing, `DnsPublisher.ApplyAsync` asks Matddns to run the rules and, with apiVersion 2, reads them back until each rule of MatOS ran
(`MatddnsClient.RunAndReadAsync`: `/run` posted once, then `GET /status` every 3 seconds, at most 3 minutes, until the pass that started after the request ended,
then the rules, inside the job): a record the provider refused fails the publication with the reason (`lastError`; each record in the job's log; the line of the
records in the first start fails with it, `AppJobs.DomainRecordsProblem`), rules that did not run in that pass or in time are said (Matddns tries again by
itself, backing off from 30 seconds to 30 minutes). Every five minutes the watcher of the notifications reads the rules again ("Notifications"). With apiVersion 1 `/run` is synchronous (120 s) and
nothing is read back. Matcad's answers are read the same way: a route or the settings Matcad stored but its Caddy refused (`applied.ok`, `ok`) is a warning in
the job's log.

**Where the records point** (the owner, 2026-11-27: "the DynDNS client, always, unless I say the IP is fixed"). After the DNS fields the first start, the
wizard and Settings, General ask in plain words *"Does your internet connection have a fixed IP address?"*: *No, it changes* / *I'm not sure* (the default)
/ *Yes, it is fixed*, with the hint that most home connections change and MatOS keeps it up to date when in doubt. *Yes* asks for the address (prefilled with
the public IP Matddns's source saw last, `DnsPublisher.DetectPublicIpAsync`; empty in the first start, nothing is asked of a third party) and accepts only a
public IPv4 or IPv6 address (`DnsIp.IsPublic`: no private, CGNAT, loopback, link-local, ULA, documentation or reserved range). Stored as
`SystemConfig.Dns.IpMode` (`dynamic` | `fixed`; "not sure" is `dynamic`) and `Dns.FixedIp`; a config without them (an install before the question) is
`dynamic`, today's behaviour. The forms preselect *I'm not sure* for `dynamic` (it means the same as *No*). `DnsTarget` turns it into the source:

| Setting | Source in Matddns | Records |
|---|---|---|
| dynamic | `MatOS public IP` (kind `PublicIp`): Matddns is the DynDNS client and follows every change | A |
| fixed | `MatOS fixed IP` (kind `Static`, `static: {ip, ipv6}`) | A, or AAAA for a fixed IPv6 address |
| through the tunnel (below) | `MatOS tunnel` (kind `Dns`: the address of the tunnel name) | A, plus `*.domain` as a CNAME to the tunnel name |

A switch (`DnsPublisher.ApplyAsync`) writes the new source first, then the group with the complete list (the rules of the records that leave go first:
Matddns refuses to drop a record a rule uses; a record whose type changes is a new one), then one rule per record with the one new source, and only then
removes the sources of the other kinds, and only when no rule uses them any more (a rule made by hand keeps its source). So there is always one group, one
source and one rule per record, and no name has two records in the list. Before apiVersion 2 Matddns never deletes a record at the provider: a record that leaves
the group stays there as it was (the wildcard CNAME after the tunnel; it is harmless, every app has its own record); from apiVersion 2 it deletes the records it
created itself. **Another DNS provider** is another kind of group, which Matddns refuses to change (`400`): `MatddnsClient.UpsertGroupAsync` deletes the group
(its rules first) and makes it again of the new kind with the same records, and the rules follow.

**Every app is reached through Matcad** (the owner's decision, 2026-11-09), with or without a domain. Under a domain the binding of `web.route` is a host route
`app.domain`; without one it is a **port route**: Matcad's Caddy listens on the app's host port (picked by MatOS, `PortPlanner`; nobody chooses it) and
proxies to the app's internal address, with `publicHost` (the address of the settings) when there is one, so the app learns its address only when it is real. An app
with a route publishes no port of its own (`BindingBroker.PortsAsync`, `ComposePorts`); Matcad publishes the ports of its port routes on its route service
(`routes.service` of its catalog entry, `caddy`). A redeploy deploys the apps first and Matcad last, so an app gives up its port before Matcad publishes it, and
deploys Matcad whenever the ports it publishes are not those of its port routes (an app came, went, or moved under a domain). A route Matcad refuses (an older Matcad
without port routes, a port taken by a route made by hand) is dropped and the app publishes its own port again. Matcad's own UI keeps its own port, and under a domain it also has its route `matcad.domain` (served by its own Caddy, the address it opens at; docs/ENGINES.md
"Routes of the engines themselves"). Installed apps open in
the window of the home screen (`js/os.js`; *Always open in a new tab* in the menu of an app), the address served by Matcad.

When the domain or the account changes (also when the domain is removed), or from the Engines tab (*Connect again*), the job `ConnectEngines` brings both in line
again and removes what MatOS created earlier and does not want any more (routes of an old domain; without a domain every route MatOS made, and the bindings
of `web.route` move from hosts to ports and back; the old cleanup leaves routes that are bindings alone).

### The free address

Who has no domain gets one from the address service (`services.mattiverse.de`, docs/SERVICES.md; `MatOS__ServicesUrl`): a name, checked while typing
(`GET /api/address/name`, open during the first-run setup and to administrators; `data-name-check` in `js/matos.js`), becomes `<name>.my.mattiverse.de`.
`SystemConfig.Hosted` keeps the name, the zone, the key (protected) and the mode. It is **a base domain without a DNS account**: the base domain is set to
it and the DNS provider of the person to none: `DnsPublisher` never writes records for it, and the wizard and the settings refuse a DNS account for
it and any other name below the zone. `SystemConfig.UsesHostedAddress` says whether the apps use it (it is the base domain); another domain in General leaves it registered and unused.

- **One certificate** for `*.<name>.my.mattiverse.de` (docs/SERVICES.md "One certificate for a free address"): the DNS challenge is the address service's
  own. `HostedCertificates` asks it once for a credential that may set only the TXT record `_acme-challenge.<name>.my.mattiverse.de` (`POST /api/v1/instance/acme`
  with the key of the name), keeps it protected (`ProtectedSecrets["hosted.acme"]` with the SHA-256 of the key it was made for: a new key or another name asks
  again; it goes with the free address), and `ProxyPublisher` gives it to Matcad as the provider *MatOS DNS* of type `acmedns` (Caddy's module, which speaks the
  API of acme-dns) and publishes the wildcard route, as for an own domain with a DNS account (`WantsWildcard`). It works in both modes. Only when Matcad lists
  the provider type `acmedns` (`MatcadClient.HasProviderTypeAsync`: its Caddy has the module) and the service gives a credential; otherwise, as before, Matcad
  gets one route per host and Caddy every certificate itself (HTTP or TLS challenge, in the tunnel through the tunnel). The routes of the apps stay as they are
  either way.
- **Tunnel** (the default): `TunnelClient` (a hosted service) keeps the control WebSocket while the address is used in tunnel mode, answers the pings, reconnects
  after 1, 2, 5, 10, 30, 60 s, and for every `open` connects the stream WebSocket to Caddy on the shared network (`TunnelTarget`: the route service of the proxy,
  ports 80/443 inside) through `TunnelPipe`. Nothing goes to Matddns.
- **Direct**: only while MatOS Services offers it (`MatOS__ServicesDirectAvailable`, `HostedAddressService.DirectAvailable`; until then the free address
  stays in the tunnel and Settings, Address does not switch), and only after the service reached the install on 80 and 443 (*Check direct access*). Matddns gets a domain group `MatOS address` of kind `DynDns`
  (the service's `/nic/update`, the name and the key), the record follows the public IP, the tunnel stops; going back removes the group. `ConnectEngines` keeps
  Matddns in line with the mode (`HostedAddressService.SyncAsync`).

*Settings → Address* shows it all; the switch and *Give the name back* run as jobs.

### The Mattiverse account

The cloud features of MatOS Services (the Mattiverse Cloud: the free address, the tunnel, the check from outside, new DynDNS names) need a **Mattiverse
account**; MatOS itself never does: at home and with a domain of its own (and its DNS account) it works without one, and a MatOS that is never linked
never calls the cloud for an account. Decided on purpose (the owner asked that people need an account for the cloud, not for MatOS): MatOS stays a
self-hosted system that runs offline.

- **The link** (`CloudLinkService`, docs/SERVICES.md "Linking a MatOS"): the device flow. The card `_CloudLink` (in the panel of the free address of the first
  start and at the top of Settings, Address; `js/cloud-link.js`, `/api/cloud/link`, administrators only) starts it, shows the user code and
  *Open the Mattiverse Cloud*; the person signs in there (or creates the account) and confirms the code; MatOS asks at the interval the cloud named
  (`CloudLinkState` keeps the waiting link in memory) and stores the key of the installation protected (`SystemConfig.Cloud`). **MatOS never sees the
  password**, and nothing of the account but its e-mail address.
- **The migration**: right after the link, a free address from before the accounts is **claimed** (`CloudLinkService.ClaimAsync`): it joins the account and
  keeps its key, so the tunnel never stops. Until a MatOS is linked its old address keeps working, and Settings, Address says that signing in adds it to the
  account.
- **What needs it**: `HostedAddressService.ReserveAsync` (the first start's test, Settings' *Get this address*) and the tunnel name of an own domain
  (`RouteService`) get their name through the account; without a link they say *Sign in with your Mattiverse account first* (code `account`). The port check
  sends the key of the free address, else the key of the link (`SystemConfigService.GetServicesKeyAsync`). An address of the account that the portal assigned
  to this MatOS (or to none) is offered in Settings, Address (*Use it here*: a new key for it, `UseAccountAddressAsync`).
- **Unlink** (Settings, a job `UnlinkCloud`): the cloud forgets the installation, MatOS forgets the free address (`HostedAddressService.ForgetAsync`; it stays
  in the account, with a new key) and `ConnectEngines` takes the routes away. **`CloudHeartbeat`** calls `GET /api/v1/installation` every ten minutes (the
  account's overview sees the MatOS online and its version); a key the cloud refuses (unlinked in the portal, the account deleted) ends the link here too.

### Reached from anywhere

The owner's rule (2026-11-27): **"The routing is different then, but the result must always be the same."** Direct or through the tunnel is MatOS's own
business: the addresses never change when it switches, the person sees one status ("Your apps can be reached from anywhere" / "Right now your apps can only
be reached at home", `Reachability.Sentence`), and the words tunnel, direct, CNAME and ports appear only under *Details* of Settings, Address (and in the
forwarding help of an own domain that is reached only at home). That help (`_Reach`) also says when forwarding cannot help: open only over IPv6 (DS-Lite), or
in general a connection that shares its IPv4 address (CGNAT); then the way is the tunnel, and `ReachView.CgnatWay` says what it still needs (the Mattiverse
account, the DNS account, or *MatOS takes care of it*). One certificate per app (`SystemConfig.Certificates`) needs the ports as well: the help says so, and only
the wildcard certificate of a DNS account works without them (`ReachView.CertificatesWithoutPorts`); the first start says it beside the choice.

- **The check** (`RouteService.CheckAsync`): `POST <ServicesUrl>/api/v1/ports/check` (anonymous, with the key when there is one; `ServicesClient.CheckPortsAsync`,
  never an exception) says per port whether 80 and 443 answer on IPv4/IPv6 and whether Caddy answers. It runs only after Matcad is there (before, nothing
  listens): the last line of the first start ("Checking whether your apps can be reached from the internet", `SetupPlan.ReachKey`, after the free address and
  the records), *Check again* (`POST /api/reach/check` queues the job, `_Reach` and js/matos.js `data-reach` ask `GET /api/reach` until the status changed,
  in a live region), and `ReachWatcher` every day (an hour after a check that could not be made), always as the job `AppJobs.CheckReach`, one at a time. At
  home (no address on the internet) there is nothing to check. The result is `SystemConfig.Reach`.
- **The decision** (`Reachability`, pure, tested): 80 and 443 open with Caddy behind them **for every visitor** is **direct**: on IPv4 when the service saw an
  IPv4 address of the connection, else on IPv6 (`PortState.IsCaddyForAll`). Open only over IPv6 beside a closed IPv4 is DS-Lite or CGNAT (`Reachability.OnlyIpv6`,
  `ReachCheck.OnlyIpv6`): visitors with IPv4 only (many mobile networks) would not get in, so it is not open. Anything else (closed, filtered, another web server)
  is **the tunnel**; a service that cannot be asked (or says `too-many-checks`) changes nothing and is no error for the person (the free address of the first
  start stays in the tunnel, an own domain stays direct). The status is "from anywhere" when the route is the tunnel or the ports are open, "only at home" when
  the ports are closed and no tunnel carries the apps.
- **The free address**: the decision switches the mode through `HostedAddressService.SetModeAsync` (direct after the service reached Caddy, Matddns's DynDNS
  group; the tunnel otherwise).
- **An own domain** (`SystemConfig.DomainRoute`, `direct` by default): when the ports are closed MatOS falls back to **the tunnel of MatOS Services** instead of
  leaving the apps at home, when it may (`SystemConfig.RoutePolicy`: `auto`, the default, or `direct` = *Only through my router*, under *Advanced* of the
  first start and in *Details* of Settings, Address) and can (a DNS account and Matddns: the records must be pointed). `RouteService.UseTunnelAsync`: a tunnel
  name registered quietly when there is none (`Reachability.TunnelName`: the first label of the domain, a short suffix when taken; `Hosted.ForDomain`: the
  person never chose it, Settings, Address calls it the tunnel name and offers no free address on top), `POST /api/v1/instance/domains {domain}` (`Hosted.Domain`),
  the tunnel up (`SystemConfig.TunnelWanted`), the records pointed to the tunnel name (the table above: the same names, the source `MatOS tunnel`, plus
  `*.domain` CNAME the tunnel name, which is how the service verifies the domain), then the wait for `verified` (`GET .../domains/{domain}`, three minutes;
  longer is said plainly, the service keeps checking). A failure while the records are pointed goes back to direct (`RouteService.BackToDirectAsync`): the route, and the records written again for this computer
  (Matddns may hold some of them for the tunnel already, and its rules would keep pointing there by themselves; the job's log says the way back, and a warning
  when the provider refuses that too). Back to direct (`UseDirectAsync`, the
  ports opened, or the policy `direct`): the records follow the IP again, the tunnel closes, `DELETE .../domains/{domain}`; the tunnel name stays for the next
  time. Matcad keeps its wildcard certificate through the DNS account either way. `ConnectEngines` keeps the registration in line with the domain
  (`RouteService.SyncAsync`: a new domain is registered, the old one taken off; without an own domain the route is direct again).
- **The pages**: the last screen of the first start (`_Reach` in `Setup/Progress`, asked again when the screen turns "ready"), Settings, General (*From the
  internet*) and Settings, Address (the same, plus *Details*). An own domain reached only at home shows the ports to forward to the address of this computer, a
  short FRITZ!Box how-to (English with the German menu names: Internet > Freigaben > Portfreigaben), and that with a DNS account the certificates work even
  without forwarding.

## Where are the backups?

**In MatDock**, which owns backups, schedules and targets: a bundle of all volumes of an app, its compose and its `.env`, or the archive of one volume, with
retention. They show up in MatDock's backup and schedule lists and are started from MatOS's *Backups* page (`BackupHub`, ids `matdock:<id>` for a bundle,
`matdock:v<id>` for a volume).

The apps that MatOS runs itself (MatDock, and everything while MatDock does not answer yet) are backed up by MatOS's own runner
(`LocalBackupProvider`, ids `local:<id>`): each volume is copied with a throw-away `busybox` container, the manifest keeps the compose files, the
variables and the image digests, so a local backup restores into a fresh MatOS. The lists are merged on one page.

- **Consistent by default.** Containers are stopped while the volumes are copied and started again afterwards, whatever happens. A live copy is
  possible and marked as such.
- **Restore** to its place first backs up the current state (switchable) and re-creates the app even when it was uninstalled; **as a copy** the volumes of a
  backup go into new volumes beside the old ones (`<volume>-copy-<date>`, MatOS's mark, MatDock refuses an existing name), which the file explorer opens; nothing
  running is touched (`BackupCopies`, `AppJobs.RestoreCopies`). MatOS's own backups only go back to their place.
- **Download** as a `.tar` to copy a backup off the host (a bundle, or the archive of a volume).
- **A restore changes nothing until it can finish** (MatDock and MatOS's own runner alike): every archive is checked against its SHA-256 (gzip's own checksum for a
  backup of an older MatOS) and unpacked into a hidden folder of the volume beside today's data; then the app stops, old and new change places by renaming, and the
  old data goes only when every volume has its new one (`Core/Backups/VolumeSwap.cs`, MatDock's `VolumeSwapCommands`). A failure on the way puts data, compose file and
  `.env` back and starts the app. The price is room for both; MatDock falls back to replacing in place, after the check, where there is none.
- **A stop in the middle is settled at the next start**: MatDock keeps a journal of open steps (`BackupStep`), MatOS's own runner `restoring.json` in the backup folder
  of the app (`BackupService.SettleInterruptedAsync`, before the first job runs): the app starts again, half an archive goes, half a restore goes back.
- Limits: backups contain secrets (the `.env`), so protect the location like the volumes; encrypted only on an S3 target (restic).

### Backup plans

The owner's words: *say when I back up which app (or all of them) or which volumes, and where to*. So the one model is a **plan = what + when + where**
(`Core/Backups/BackupPlan.cs`), made in one guided form (`Pages/Backups/Plan`: 1 What, 2 When, 3 Where) and shown in one list (`Pages/Backups/Index`, above the
history). A plan **is a MatDock bundle schedule** (`PlanSchedules`: the body MatOS sends and the plan it reads back; docs/ENGINES.md "Backup plans"); MatOS keeps
nothing of it but what MatDock lists.

- **What** (`PlanWhat`): *all apps* (a schedule without stacks: every stack with MatOS's mark, so an app installed later is in it), or *chosen apps and volumes*
  (`stacks` and `volumes`). A backup of an app holds all its volumes, its compose file and its settings and puts the app back whole; a volume is copied as it is
  (MatDock's volume archives). Volumes are MatDock's (`VolumeService`): an app's, a data folder, a volume of MatOS. A network share is left out (its data is
  elsewhere).
- **When** (`PlanWhen`): every day / week / month (on day 1 to 28) at a time, *by hand only* (`manual`: never by itself), or an advanced cron of five fields.
  A preset becomes cron (`0 3 * * *`, `30 4 * * 0`, `0 3 15 * *`) and a cron that is a preset comes back as it (`FromCron`), so a plan made in MatDock or by an
  older MatOS is shown in words. The times are of the **browser's time zone** (`js/matos.js` fills `data-time-zone`; the cron carries `CRON_TZ=<zone>`, which
  MatDock understands); a schedule of an older MatOS stays in UTC and says so.
- **Keep** (`PlanKeep`): the last N, or **daily for 7 days, weekly for 4 weeks, monthly for N months** (restic's `forget`: the newest of each of the most recent
  days, ISO weeks and months that have a backup), per app and per volume, only the plan's own backups. The same rule (`PlanKeep.Select`) is MatDock's.
- **Where**: this machine or a **target** (below), made once with *Test connection* and chosen by every plan; *Add a target* in the form comes back to it.
- **Stop the apps** while they are copied (on by default), and **Pause** (the schedule's `enabled`); *Run now* also runs a paused plan or one by hand
  (`POST /backup-schedules/{name}/run`; the job `AppJobs.RunPlan` waits for the end and fails when the run failed).
- **The list** shows per plan what, when (and its zone), where and what it keeps, the last run (OK or failed, with the size MatDock wrote, `lastRunBytes`), the
  next run, *Run now*, *Pause*/*Resume*, *Edit*, *Delete* (the backups stay). Below it the **history** of every backup (toolbar: search, app or volume, plan,
  status) with *Restore*, *Download* and *Delete*; a backup names the plan that made it (`scheduleName`).
- **A failed run raises a notification** (`NotificationWatcher`: the key `plan:<id>`, resolved by the next good run; a failed bundle also raises `backup:<id>`).
- **Nodes**: MatDock runs a schedule in one environment, so a plan holds the apps of this machine and its volumes, and has a copy `<name>-node<id>` on each node
  that runs some of its apps (all apps: every node with apps). `SyncNodeSchedulesAsync` places them again after a save and after an app moved; the list shows a
  plan and its copies as one (their apps together, the newest run, failed when one failed), *Run now* runs them all.
- **Where a new plan runs**: in MatDock when it answers; a plan of only the apps MatOS runs itself (MatDock's own stack) stays with MatOS's own runner, which
  knows one app or all, daily or weekly, the last N, this machine (`LocalBackupProvider.CannotRun` says what it does not). A plan that mixes the two is refused
  with the reason.
- **An older MatDock** (apiVersion below 10): a plan does what the schedules did (one app or all, daily or weekly at a time in UTC, the last N); the page says
  that the engines need an update for the rest, and the form refuses it with that reason.
- **Migration**: nothing is converted. The schedules MatOS made before are MatDock bundle schedules with `frequency`/`time`/`weekday`/`retention` and read as plans
  of that (`PlanSchedules.FromSchedule`); MatOS's own `BackupSchedule` rows are plans of its own runner (`LocalBackupProvider.ToPlan`); targets are the same.
  Saving such a plan in the form writes it in the new fields.
- **One click**: *Getting started* (and an empty list of plans) offers *Back up all apps every night* to the default target (else the first) once a target exists:
  all apps, 03:00 of the browser's zone, daily for 7 days and weekly for 4 weeks (`GettingStarted.NightlyPlan`; the last 7 with an older MatDock). The apps MatOS
  runs itself (MatDock among them) are not in a plan of MatDock: each that no task holds gets a task of MatOS's own runner, every night on this machine, the
  last 7 (`BackupPlans.MakeNightlyAsync`), so *all apps* is true.
- MCP: `list_backup_plans` and `run_backup_plan` (a job).

### Backup tasks

The owner's words: *the Backup app more like Synology (Hyper Backup) and prettier, more modern*. The pages show the plans as **tasks**; the model stays the plan
above, nothing new is stored. `Core/Backups/BackupTasks.cs` (pure, `BackupTaskTests`) reads the lists the engines give:

- **A task** is a plan with the backups it made (`Belongs`: a backup names its plan and comes from the plan's engine; MatDock names it, `scheduleName`, and
  MatOS's own runner writes it into the note, `Plan '<name>'` or `Schedule '<name>'` of an older MatOS, read by `LocalBackupProvider.PlanOfNote`). The backups
  no plan made (by hand, before an update, of a deleted plan) are one more task, *Backups by hand* (`BackupTasks.OtherId` = `other`); a new plan takes on none.
  **A task keeps its name**: the name is what ties its backups to it (MatDock knows a schedule only by its name and has no rename, and replaces a schedule
  of the same name), so the wizard asks for it once, refuses a name a task or the backups of one already have (a name made from what and when gets a number),
  and shows it read-only when the task is edited.
- **A run** (`Runs`): MatDock keeps one backup per app and per volume, not the run, so backups that follow each other are one run until an app or a volume comes
  a second time (*Back up now* soon after the night is a run of its own), the plan's mark of the last run lies between two backups (MatDock marks a run when it
  ends, MatOS's own runner when it queues it: either way a border; not while the plan runs), or three hours pass without one (`GapFor`, the same for every
  rhythm: a backup starts when the one before ends). Its key is the id of its first backup (the lowest number of the same moment).
- **The state** in one word (`StateOf`): *Running* (MatDock says so, or a backup of it is being made); else how the newest run ended when it started after
  the plan's mark of the last run (always so for MatOS's own runner, which marks a run when it queues it); else the mark (`lastRunOk`), but a run where one
  app failed is *Failed* even when the last word was good; else *Never run*. *Paused* is a pill of its own. The last run, its size and what failed
  (`FailureOf`: the errors of that run, else the engine's word) come from the same run.
- **Progress** (`ProgressOf`): MatDock reports no percent, so a running task counts the finished backups of its newest run out of what it backs up (the
  installed apps of its engine) and names the one being made. The newest run is this one while a backup of it is being made, when it started after the plan's
  mark, or, with no mark, when its last backup started less than 45 minutes ago (`BetweenBackups`). While a part of a plan runs, the plan's own mark counts,
  not a copy on a node that ended early (`PlanSchedules.MergeLastRun`).
- **What a plan protects** (`AppsOf`): a plan only backs up the apps of its own engine (MatDock its stacks; MatOS's own runner the apps MatOS runs itself,
  MatDock among them), so a plan of all apps holds the installed apps of its engine.
- **The strip on top** (`Overview`): the installed apps a task backs up by itself (on, not by hand only) of all apps, the last backup that worked, what needs
  attention (tasks whose last run failed; an app or volume whose newest backup of all failed outside a task: a newer one by a task clears it, an app that is
  gone does not count), and the space the backups that worked take.

The pages (`Support/BackupBoard` loads it once per request, the engines one at a time; `css/backups.css` with classes `mv-bk*`, loaded through
`ViewData["Backups"]`; `js/backups.js`):

- **`/Backups`**: the strip (`mat-stats`), *Create a task*, *Restore*, *Back up an app now*, then **a card per task** with its state (a tile of a shape and a
  tone, a pill), the last run, the next run, the schedule in words, the target and the size, *Back up now*, *Restore*, *Details*; while one runs the strip and
  the cards are fetched again (`data-live`: a menu, a question and the focus stay; with `data-live-end` the page stops asking once the run is over). Cards rather than the list of the CRUD rule: a task is a thing with a state, two times, a rhythm, a place and a size, and buttons of its own, and a
  person has a handful of them (Hyper Backup's task list). The list of the CRUD rule is **`/Backups/History`**: every backup with the toolbar (search, app or
  volume, task, status, sort), *Restore*, *Download*, *Delete* and the pager. Tabs: Tasks, All backups, Targets.
- **`/Backups/Task?id=`** (a plan's id, or `other`): the head (state, what, when, where, how long; *Back up now*, *Restore*, *Edit*, a menu with *Pause* /
  *Resume*, *About the integrity check* and *Delete the task*; while it runs its head, actions, progress, tabs and tab are fetched again, until it is over), then the tabs **Overview** (the last and the next run, the versions, the space; a chart of the newest 24
  runs, the height the size each wrote, the tone how it went; the recent runs), **Versions** (the version browser: an app or a volume on the left, its versions
  on the right with *Restore*, *Download*, *Delete*), **Settings** (what, where, when, how long, and the integrity check) and **Log** (every run as a timeline,
  and the jobs of *Back up now* with their live logs, found by their title: a job keeps no plan id, so an earlier task of the same name shows its jobs too).
- **`/Backups/Plan`**: the wizard of the toolkit (MatDesign FORM-26, `data-wizard`, one form): **What → Where → When → How long → Summary**; the summary follows
  the fields (`js/backups.js`) and carries the name and *on/paused*. *How long* offers **Smart recycle** (daily for 7 days, weekly for 4 weeks, monthly for 6
  months: `PlanKeep.Tiers`, the tiers of MatDock), tiers of one's own, or the last N; where the tiers cannot run (an older MatDock, MatOS's own runner) it starts
  on the last N (and on this machine for MatOS's own runner). An edited task opens on its summary. `?app=<slug>` starts a task for that app (the tab Backups
  of an app offers it). *Add a target* in step 2 posts the form, keeps it for one request and comes back to it with the new target chosen. The server's errors
  open their step. MatOS changes, pauses and deletes only the tasks it made (`Ours`, checked by every handler).
- **`/Backups/Restore`**: four steps, one page each (FORM-26 server-driven): **the task → the version (a run) → what (an app or a volume of it) → how** (to its
  place, or as a copy into new volumes), then a job with its live log. A link with `id` (a backup) starts on the last step; Back goes through the steps.
- **The tab Backups of an app**: the tasks that hold it, a warning and *Create a task for it* unless one of them backs it up by itself (the rule of the strip),
  then its versions with *Restore*. A network share is not offered in the wizard (it is named as left out) and the server drops one that is posted.
- **Not offered by MatDock** (docs/ENGINES.md "Not offered yet"), so the pages say so rather than pretend: an integrity check of a stored version on demand
  (a damaged archive is only found while it is restored, and a restore to its place empties the volume first: the Settings tab says so and offers the
  restore as a copy, which touches nothing running), and
  looking at single files inside a version (restore it as a copy and open the copy under Files).

### Backup targets

Besides this machine a backup can be kept on another one: a **network share** (SMB), a **WebDAV** folder (Nextcloud, ownCloud), an **SFTP** folder (an SSH
server, a NAS), an **FTP** folder (FTPS explicit or implicit, or plain FTP) or a bucket of an **S3-compatible** storage (AWS, MinIO, Wasabi, Backblaze). The
targets are **MatDock's** (`/api/v1/backup-targets`, docs/ENGINES.md): MatDock writes the backup there while it is made, lists it with its target and reads it
back for a restore, so a target needs nothing in MatOS but its settings. MatOS shows them in its own words under *Backups, Targets* (`Pages/Backups/Targets`,
`TargetEdit`; `Core/Backups/BackupTargets.cs`) and never names the engine there:

- **Create, change, test, delete.** A new target is tested at once (a file is written and deleted); *Test connection* tests the form as it is. A
  password or key is never sent back to the page (`hasSftpPassword` …): the field says *Stored* and a blank field keeps it. The kind cannot change.
- **SFTP pins the server's key**, **FTPS its certificate**, on the first connection (as MatDock's SSH environments do) and refuses another one later; *Forget it*
  is for a server that was set up again. SFTP: password or private key (OpenSSH/PEM, no passphrase), both encrypted in MatDock. FTP without a user logs in
  anonymously; plain FTP is offered for a network one trusts.
- **S3** is a restic repository of MatDock (`s3:<endpoint>/<bucket>/<folder>`, the keys as `AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY`, an encryption password
  that is asked once and cannot be changed): restic encrypts and deduplicates, MatDock creates the repository on the first test. A restic repository MatOS did not
  make stays *restic repository* and can only be chosen.
- **Where a backup goes**: a plan and *Back up now* choose *This machine* or a target; the **default target** is preselected and also takes the
  backups MatOS starts itself (before an update, before an uninstall: `BackupDestination.Default`). Retention is the plan's.
- **Only MatOS's own targets** (`managedBy: matos`) are changed or deleted; one set up in MatDock is listed and can be chosen. MatDock refuses to
  delete a target that still keeps backups or that a plan writes to, and MatOS shows its reason.
- The apps MatOS runs itself (the engines) keep their backups on this machine: MatOS's own runner has no targets.
- A MatDock without the API (older than apiVersion 5) makes the page say that targets cannot be used now; backups stay on this machine. FTP needs apiVersion 10
  (the kind is offered only then).

## Where are the compose files?

Of the stacks that MatDock runs: **in MatDock** (below its data volume), one text per stack, which is what the user sees and edits there.
Of the stacks that MatOS runs itself: on the MatOS data volume, `/data/apps/<app>/` with `docker-compose.yml` (the rendered file) and
`.env`, so `docker compose -p matos-<app> -f ... up -d` works by hand.

**Rule for catalog entries:** use named volumes, not relative bind mounts. `docker compose` runs inside a container (MatOS's or MatDock's), so a relative
path would resolve inside that container and not on the host.

## Where does the catalog live?

**In MatOS** (`src/MatOS.Core/catalog/apps/*.yml`, embedded, plus `/data/catalog/*.yml` and the app sources, see "App sources"). A catalog entry is a compose file with an
`x-matos` block ([CATALOG.md](CATALOG.md)): data, not code. The older matOS desktop (Real-TTX/MatOS-legacy) kept its catalog in C# code, which makes every new app a release; here it is a file.
A user file with the same `id` replaces the built-in entry. The three engines carry `core: true` and a `provision` key that names what connects them.

All apps and engines share the Docker network `matos` with MatOS itself (it attaches itself on start), so they reach each other by container name
(`matos-<app>-<service>`). If Docker's address pools are used up, `MatOS__NetworkSubnet` gives the network an explicit subnet. An app may be put on a network of its own
or into groups instead or as well; the system parts follow it ("Networks" below).

### App sources

The owner adds **Git repositories of catalog entries** in *Settings, Store* (an administrator's tab): their apps show in the store with a pill naming the source and the
filter *Source*. The catalog is read in layers, and the first layer to name an id keeps it (`CatalogService`):

1. the **built-in** entries (the engines among them);
2. the owner's **own files** in `/data/catalog` (the one layer that may replace a built-in entry, as before);
3. the **app sources**, the official one first (none yet), then in the order they were added: an entry whose id is already there is not offered and its source lists
   the conflict; `core: true`, an engine's role, a `provision`, `madeHere` and the ids `made-…` are refused (the official source may offer a role and keeps the state its
   entries name; every other source's apps are `third-party`);
4. the **App Builder's** entries (`made-<slug>`, never in the store).

**A source** (entity `AppSource`): a name, the https address of the repository (GitHub first, any Git host), a branch (empty: the default one), a folder (empty: the root),
an access token for a private repository (kept with the secret protector, never shown again; sent only over https) and on/off. Its state is its own columns: the last
fetch, the last good one, the commit, the branch read, the error in plain words, and the job of the last fetch.

**The fetch** is a job (`JobKind.Source`, `AppJobs.FetchSource`): when the source is added or its address, branch or token changes, on *Fetch now* (one source or all) and
once a day (`SourceWatcher`, every half hour it queues the sources not fetched for a day; one fetch at a time per source). The image has **no git** and needs none
(`SourceFetcher`): the commit of the branch comes from git's smart HTTP ref advertisement (`<repo>.git/info/refs?service=git-upload-pack`, `GitRemote.ParseRefs`, which every
Git host answers and which names the default branch), and the files are the host's **archive of that commit** (`GitRemote.ArchivesOf`): GitHub's codeload (its API with a
token), GitLab's API, Bitbucket, and for any other host Gitea's address (Forgejo, Codeberg) and then GitLab's. The same commit as last time downloads nothing. The zip is
unpacked into `/data/sources/<id>/next` without the folder around the repository and with only the entries and their pictures (`.yml`, `.yaml`, svg, png, webp, jpg, gif;
no link, nothing outside the folder, limits on size and count), then put in place of `/data/sources/<id>/repo`. A fetch that fails keeps the files of the last good one:
the store keeps its apps, the source shows the error.

**Reading a source** (`SourceFolder.Scan`): one app (`matos.yml` in the folder) or many (`*.yml` with an `x-matos` block in the folder, and `*/matos.yml` one level down).
An entry can be 512 KB and all of a source 4 MB together (`MaxSourceBytes`), because the store, the home screen and every page of an app wait while the catalog is read.
An entry that does not parse is a problem of the source, never a crash (nor one written to end MatOS, see "YAML of anyone" below); whatever else goes wrong with one
source is a problem of that source, so the store, the home screen and the page that removes it stay (`CatalogService.Load`); the pictures are files of the repository relative to the entry, served at
`/store/source/<id>/<path>` (`SourceEndpoints`: signed in, pictures only, inside the folder, with the policy of the App Builder's icons). *Settings, Source* lists the
source's apps and every problem (the file and why).

**YAML of anyone** (`Catalog/YamlText`): an entry of a source and a stack changed in MatDock are texts MatOS did not write, and a small one can say a lot: an alias
(`*name`) stands for a whole block, and aliases of blocks of aliases multiply (500 bytes, ten million values). So every YAML MatOS reads goes through `YamlText`
(`Load` for nodes, `Deserialize`). It walks the text once and counts what its aliases repeat without writing them out: more than 50,000 values or 4,000,000 characters are refused, whatever the
size of the file (the compose file of Sentry, with 53 services that share their blocks, repeats 3,700 values). Refused too: an alias before its anchor or inside the
block of its own anchor (it would hold itself; also when the name was given again inside, `&a [&a v, *a]`, because YamlDotNet writes that one as `&a [*a, *a]`), and more than
100 levels, wherever they are, those of an alias's block included: YamlDotNet skips an unknown key of an entry without a limit, and each level there costs as much as all levels above it. Whatever YamlDotNet throws
for a broken text comes out as a `YamlException`. And more than 100 keys that are a list or a mapping (`? [a, b]`, which Docker Compose does not have): YamlDotNet gives many
different ones the same hash and compares each with each, 13 seconds for a text of 400 KB. A refused entry is a problem with that reason in the store's settings; a refused stack is treated like any text that is not YAML
(`ComposeSha` is then the hash of the text). Only what aliases repeat counts, never the size of a text. The name of a
service has at most 128 characters (`CatalogParser`), because every mount of a data folder repeats it. An empty text in an entry (`tagline:`, `type:` of a variable) counts as not there, as does a variable
without a `key`, and one the entry needs (`id`, `name`) is a problem of this entry. The App Builder writes its entries
itself, every word of the AI and the person quoted, so they have no aliases; they are read the same way. `YamlTextTests` has a prepared file per way and holds that no source
reads YAML past `YamlText`.

**Shared blocks** (`Catalog/YamlBlocks`): for YamlDotNet an alias is the very node of its anchor, so whatever is written into one service would be in every service that shares the block, the password of
the app's mail account too; and a merge key (`<<`) is a key like any other, so an `environment` added beside it hides the one the service takes over. So `ComposeRenderer` writes into a copy in which
every service has blocks of its own (`WriteOut`: no anchors, the merge keys of the services resolved as Docker Compose does), and what MatOS reads of an entry's services (images, ports, networks, mounts)
is the same (`Load`, for plain values `Merged`). The written text has a limit (`Write`: 4,000,000 characters and twice the entry), because every repeated line gets the indentation of its place. An app
installed while MatOS did not see a volume of a shared block may have a further folder just there: it stays (`AppMounts.Validate`), and the entry's mount at that place is left out. The text of an entry
without shared blocks stays as it was, so its containers are not made again; the one exception is a key without a value inside a line (`{ data: }`), which YamlDotNet would write as an empty text. `SharedBlockTests`.

**An installed app remembers its source** (`InstalledApp.SourceId` and `SourceName`, shown on its page). Its entry is updated with the source's next fetch, and the update
check of the app works as for every app. A source switched off or removed takes its apps out of the store (removing also deletes its files); an app installed from it keeps
running, but cannot be redeployed or updated until a source offers its entry again (as an own file that was removed).

**Trust.** Adding a source says plainly that its apps run with access to this computer's Docker; the page of such an app in the store names the source. The store run from
MatOS Services (the official store, a wish of before) fits in as a source with `Official = true`: first in the order, its states kept; nothing sets it yet.

## The Task Manager

`/Tasks` is a task manager like that of a desktop system, inside MatOS's window. It only **reads** from MatDock (the owner's rule: MatOS asks the engine):

- **The host** in five cards: processor, memory, network, disk activity (each with a small chart) and storage (a meter); under them the uptime, how many
  containers run and the version of Docker. MatDock's `GET /api/v1/host` is a live reading (at most three seconds old, with the cores, the sizes in bytes and the
  uptime); an older MatDock answers 404 and the last reading of its environment (percent only, up to five minutes old) stands in.
- **What runs, by app** (`Core/Tasks/TaskBoard`): an app of MatOS is one group of its containers (its compose project); MatOS itself (its container and the rest
  of its project) and the engines are *System*; the rest of the host is *Something else on this host*, grouped by compose project or as a lone container. A group
  is a group of the toolkit's table (LIST-16), closed at first, with the sums of its containers; the list sorts by processor, memory, network, disk or name.
- **Rates and charts** come from `TaskMonitor` (a singleton, memory only): MatDock says the network and disk I/O of a container as totals since it started, so a
  rate is the step between two readings; the charts keep the last 60 readings. It only learns while somebody looks, which is all it is for. When nothing moved at
  all, the reading was MatDock's shared `docker stats` again and the last rates stay.
- **Live:** `js/tasks.js` asks `/Tasks?handler=Live` (the same query as the list) every three seconds and puts the numbers in place; the server writes the
  numbers (`Support/TaskView`), so the page and its JSON say the same. When the rows themselves change (`data-signature`: which there are, running or not, what
  can be done) it fetches the list again. It waits while the tab is hidden or a question is open.
- **Actions** (administrators only, the folder is AdminOnly; each asks first): an app restarts, stops and starts as an app (its lifecycle job, as on its page), a
  container on its own (`AppJobs.ContainerAction`, MatDock does it). Only what MatOS runs: never MatOS itself or MatDock, an engine only restarts, and nothing
  else on the host is touched (its log can be read). Without MatDock nothing can be done and only MatOS's own containers are listed.
- The log of a container (`/Tasks/Log`) opens in a window of its own and follows by itself.
- **A tab per node** ("Nodes" below): with other nodes the page shows one tab each (`?node=<id>`, kept through the tools and the live answer); the host, the
  containers, the charts (`TaskMonitors`: one monitor per node) and the actions are of that node, asked from MatDock with `?environment=`. A node that is offline
  is not asked: the page says so.

## Nodes: more than one Docker host

The owner runs several VMs (2026-11-27: "three VMs in the homelab"). A **node** is a Docker host that MatOS installs apps on. A node **is a MatDock
environment** (the engine owns it, as it owns the stacks): MatOS keeps no list of its own, it asks MatDock (`GET /api/v1/environments`) and writes through it.
The machine MatOS runs on is MatDock's local environment, *This machine*; every other node is an SSH environment.

- **Adding a node** (*Settings, Nodes*, `Pages/Settings/Nodes`, `Core/Nodes/NodeService`): a name, the address of the VM and the SSH user (in the group
  `docker`). MatDock makes a key pair (`PUT /api/v1/environments/ssh/{name}`, `managedBy: matos`), MatOS shows the public key with the one line to put it
  into `~/.ssh/authorized_keys`, and *Test connection* (`POST /environments/{id}/test`) says whether Docker answers. The key never leaves MatDock; the
  host key is pinned on the first connection (MatDock's rule). A node set up in MatDock itself is listed and used too, but only MatOS's own are removed,
  and only while no app runs there (`DELETE /api/v1/environments/{id}`, MatDock refuses while it has stacks there).
- **Installing on a node:** with more than one node the install form asks *Where should it run?* (default *This machine*). The app remembers it
  (`InstalledApp.NodeId`, MatDock's environment id; `null` = this machine) and every call of MatDock for it carries `?environment=<id>`: deploy, update,
  start and stop, logs, backups, removal. The engines always run on this machine, and so does everything while MatDock is not there.
- **The network across nodes is the address of the node and a port** (the owner's choice; no Swarm, no overlay). The shared Docker network `matos` exists
  on this machine only, so an app on another node is rendered without it (`ComposeRenderer`, `ComposeTarget.Remote`) and always publishes the port of its web
  page there; its port is planned free on that node and on this machine (the proxy may serve a port route with the same number). Its internal address is
  `http://<address of the node>:<port>` (`AppAddresses.InternalUrl`): the route of Matcad points there, and the platform API is asked there.
- **Bindings of an app on another node** (`BindingBroker`): `web.route` works as everywhere (Matcad on this machine proxies to the node). For the others the
  values the provider answers are made reachable from the node: the provider's internal address becomes its public address (MatIdentity under the domain or
  the address of this machine). A value that names a container of the shared network (MatSMTP's relay host) becomes the address of this machine when the
  provider's entry publishes that port for the nodes (`nodeListen`, docs/CATALOG.md "For the apps of the nodes"): MatSMTP's relay port 2025 listens on the
  loopback of this machine until an app on a node is bound to it; then MatOS sets its variable `NODE_LISTEN` to `0.0.0.0` and deploys it again with the app
  (`BindingBroker.OpenForNodesAsync`), and the app gets `MATSMTP_HOST` = the name of this machine of Settings, General (`BindingBroker.NodeHost`: never the
  loopback), port 2025, its relay user, no TLS (MatSMTP takes a relay user's sign-in without TLS from private networks on that port only, and relays without a
  sign-in only for the loopback, so it is no open relay; the password goes over the LAN in clear text, as on the shared network). Without a name of this machine, or
  for a provider without `nodeListen`, such a binding is removed again and the log says so; the app keeps its own settings for it.
- **Seeing the nodes:** the Task Manager has a node switcher (`/Tasks?node=<id>`): the host, the containers and the charts of that node, live from MatDock
  (`/host` and `/containers` with `?environment=`). *Settings, Nodes* lists each node with its state, Docker version, load and its apps. The app page names
  its node. A node that is offline is not asked by the pages (its apps show *Node offline*), so a VM that is down never slows the home screen.
- **Backups and updates per node:** a backup of an app is made by MatDock on the app's node and kept where its target is; the list of backups asks every
  node that has apps. An *All apps* schedule exists once per node (MatDock runs a schedule in one environment): MatOS writes `<name>` for this machine and
  `<name>-node<id>` for each other node with apps, and treats them as one. Updates (by hand and the automatic ones) run per app, so on its node.
- **The operating system of a node** is updated and restarted as this computer's, through MatDock with `?environment=<id>` ("The updates of this computer"
  below "Every node"): a block per node on Settings, Updates, the same block on the page of the node, Update all and the night take the nodes before this
  computer, and a node's restart never locks the update screen.
- **Moving an app to another node** (*Move* on the app page, a job `AppJobs.Move`): a consistent backup on the old node (containers stopped), the
  stack is rendered for the new node and saved there, MatDock restores the volumes of that backup into the new node (`POST /backups/{id}/restore` with
  `environment` and `volumesOnly`, MatDock apiVersion 8), the app is deployed there and waits until it runs, the bindings and the route follow its new
  address, and only then the stack on the old node is removed with its volumes (the backup stays). A volume MatDock restored there has no label of compose, so `compose down -v` would leave it: an uninstall with its data also removes the app's own volumes by name (`AppService.OwnVolumeNames`; never one the person chose). A failure before the app runs on the new node leaves it
  on the old one and starts it again.
- **Files and the volumes per node** (owner, 2026-12-07: *"finish the nodes"*): a volume is of one computer, so every page of the volumes and of Files shows the
  volumes of one computer at a time and names it with `?node=<id>` (none: this machine), as the Task Manager does (`Support/NodeQuery`). MatDock answers every
  call of `/volumes` and of the files of a volume with `?environment=<id>` (`MatDockClient`: each call takes the node, `At`); `VolumeService` and
  `FileManagerService` pass it on, the owner of a volume is only an app of that computer (`VolumeService.AppsOn`), and the choices of a volume only the apps there
  (`ChoicesByVolumeAsync`). Files has the computers at the top of its places (`FileGroups.Computers`: *This machine* first, then each node by name; one that is not
  online says so and is not asked, `VolumeService.NodeProblemAsync`), the views Apps and Volumes per computer, and every file operation of `/api/files` on that
  node (every call carries `node`; a node that is not online answers 409 with the reason). **Copy to** and **Move to** offer every computer that is online (the
  computer shown first): within one computer MatDock's transfer does it (it mounts both volumes in one helper there); to another one the call names it
  (`toNode`: `0` this machine, else the node) and MatOS carries the bytes as a job (`FileJobs.TransferAcross`, `FileManagerService.RunAcrossAsync`): each file read
  from the one and written in parts of 16 MB into the other, a folder with everything in it, a name that is taken gets a free one, and a move removes the thing on
  the old computer only when all of it arrived. Paste and a drag stay within the computer shown.
  The recent folders and the favourites are kept per computer. `Volumes/Index` (a tab per computer), `Details`, `Edit` (a local volume, a folder or a share made
  on the node) and `Assign` (only to apps on that node; a copy is made there) take `?node=` too.
- **The storage of an app on a node:** the tab *Storage* of its page asks its node (`StorageOfAsync`: the volume, its size, `GET /volumes/{name}/space`) and links
  each volume to its page there; a node that is not online is not asked (the tab says so). *Data folders* offers the volumes of the app's own node (its own, a
  local volume, a folder or a share made there, `NewShareDialogView` with the node); `ComposeRenderer` renders them for a node app as here (external volumes, the
  further folders, `nocopy` on a share: `SharesAsync` asks the node). The install form asks *Where it runs* first, in *Before you install*: another computer
  draws the form again with the volumes of that computer (`OnPostWhereAsync`; js/volumes.js presses *Show its volumes* on the change of the list), its free space,
  a new share or folder made there, and the networks of that node; `PrepareInstallAsync` checks that every chosen volume is on that node.
- **What runs on this machine only** (`AppService.LocalOnly`): an app of the App Builder (`CatalogApp.MadeHere`) and an entry whose stack has an image only this
  machine has (`build:`, `pull_policy: build` or `never`, `ImagePreflight.HasLocalImages`): no other node can pull it. The install form offers no node for it and
  says why, `PrepareInstallAsync` refuses one, and `AppService.CannotMove(app, catalog)` keeps it here (*Move* on its page, the MCP). An app that keeps data on
  volumes of its choice does not move either (`ChosenVolumesProblemAsync`): they are of its computer and the backup that moves it leaves them out.
- **What a node needs:** Docker with the compose plugin, SSH reachable from MatDock's container, a user in the group `docker`, and the ports of its apps
  reachable from this machine (the proxy) and from the browsers (an app without a domain is opened at the node's address). For mail through MatSMTP its apps
  reach port 2025 of this machine by the name of Settings, General.
- **What stays on this machine** (by design): the engines, an app of the App Builder and an image only this machine has (no registry a node could pull it from).

## Volumes and the file explorer

The owner (2026-11-27): the apps need data volumes one can point them at, network shares too (the photos of MatPhoto on the NAS), and MatOS a volume management
with a file explorer, even where an app could reach the share itself. The volumes are **MatDock's** (the rule "read and change through the engines"): MatOS keeps no
list of its own, it asks `/api/v1/volumes` (MatDock apiVersion 9, branch `feature/volumes-api`, docs/ENGINES.md) and writes there with `managedBy: matos`.

- **Every volume of an app, at install** (owner, 2026-11-30: *"I want to see which volumes an app creates when I install it, and assign others, an SMB drive for
  example"*). Every named volume of an entry's compose file that a service mounts and that is not external is a **data folder** (`CatalogParser.ReadFolders`): the
  ones the entry names in `folders` keep its words (docs/CATALOG.md "Data folders"), every other one is found by MatOS, named after its volume (`db-data` is *Db data*) and described by where it
  is mounted (`CatalogFolder.Guess`: a database, settings, logs, backups, media, files, a cache, data; *The database of db.*). An engine (`core`) keeps only the folders
  it names. The store page of an app has them **in sight before the Install button** (owner, 2026-12-04: *"assigning volumes is missing when I install an app"*; the
  fold *Storage* was overlooked): the card *Before you install* holds the answers the app cannot do without, the choices for the home screen (docs/CATALOG.md "Choices
  for the home screen") and *Where it keeps its data* (`_DataFolders`, with the free space of this machine from MatDock's reading of the host): each volume with what it is
  for and where it is inside the app, on **a new volume of its own** (the default), **a volume of MatOS** (on this machine, a folder of this machine or a share),
  **another volume of this machine no app owns** (left over from an app that was removed), **a folder of this machine** or **a new network share** made right there
  (`_NewShareDialog`, js/volumes.js: tested, then made with the mark of MatOS, `Volumes/Edit?handler=Quick`). A database is
  said to want this machine (on a share it is slow or breaks). The volume of another app is not offered: removing that app would take it along (copy it first, below).
- **Further folders** (`AppMounts`): a volume at a path of the person's choosing in one of the app's services, read-only or not (an SMB drive at `/mnt/photos`). They
  are the variable `MATOS_MOUNTS` (`service|volume|/path|ro;...`, kept with the app's variables and in its `.env` like the folders); `ComposeRenderer` adds each as an
  external volume `matos-mount-<n>` and a mount of its service, with a label `matos.mount.<n>` so compose re-creates the container when it changes. A path is a plain
  absolute path of letters, digits, spaces and `. _ - @ +`, never the system of the container (`/`, `/etc`, `/usr`, anything below `/proc`, `/sys`, `/dev`, `/run`) and
  never a place the app mounts itself; at most 20. An update of the entry never fails on them: one that no longer fits is dropped.
- **The choices stay** on the app's page *Data folders* (`Apps/Folders`, every app but an engine): the same partial, saved, the app deployed again without new images
  (job `Redeploy`); the files of the old place are not moved (copy them in Files). The choice of a data folder is the variable `MATOS_FOLDER_<VOLUME>`; `ComposeRenderer`
  writes the chosen volume as `external: true` with its name, and a folder the app only reads (`readOnly`) is mounted read-only. A folder the entry names is labelled
  `matos.folder.<volume>` always (`own` or the volume), one MatOS found only when it is put elsewhere, so an app that never chose keeps its containers. An app on
  another node chooses among the volumes of its node in the same way ("Nodes" above). MatDock leaves a share out of the app's backups.
- **The list** (`Pages/Volumes/Index`, `Core/Volumes/VolumeService`): the volumes of the apps (the compose project of the app is the volume's stack), MatOS's own and
  every volume an app uses; the kind, the app it belongs to, **who uses it** (the containers that mount it, and the apps that chose it for a data folder or a further
  folder, `VolumeService.ChoicesByVolumeAsync`) and its size (Docker's `system df`; a share says *On the share*). Filters by kind, by whom it belongs to and *In use* /
  *Not used by anything*; the volumes of MatOS that nothing uses can be chosen and **removed at once** (`data-selectable`, confirmed). Without MatDock's volumes API the
  page says so and nothing else.
- **One volume** (`Volumes/Details`): where its files are, its size, who made it, who uses it and as what (with a link to change it), and what can be done: its files,
  **give it to an app**, test, change (a share of MatOS), remove (only MatOS's own that nothing uses and no app has chosen).
- **Give to an app, copy** (`Volumes/Assign`, `VolumeJobs`): the volume becomes one of an app's data folders or a further folder at a path; the app is deployed again
  (job). A volume of another app is **copied first** into a new volume of MatOS (MatDock copies what it holds, `POST /volumes/transfer` with the root; job `Volume`) and
  the copy is given; a volume can also only be copied.
- **A folder of this machine** (owner, 2026-12-04; MatDock apiVersion 13, kind `folder`): a volume that points to a folder the person names (`/srv/photos`,
  `/mnt/disk2/media`), a bind of Docker's local driver (`type=none`, `o=bind`, `device=<path>`), so the file manager, the backups and the tests treat it like any volume
  and the files stay in the folder. The folder must be there already; MatDock tries it in a helper before it keeps the volume. A path of the system is refused by MatOS
  (`VolumeService.FolderProblem`: not `/`, `/etc`, `/usr`, `/proc`, `/var/lib/docker` …, no `..`, comma or quote) and again by MatDock. It is not read-only itself
  (say read-only where an app uses it). Offered only when MatDock has apiVersion 13 (`VolumeService.CanMakeFoldersAsync`).
- **A volume of MatOS** (`Volumes/Edit`): on this machine (a plain local volume), a folder of this machine, or a network share, **SMB/CIFS** (server, share, a folder in it, user, password, domain,
  version) or **NFS** (server, exported path, version), read-only or not, more mount options. MatDock makes it with Docker's local driver (`type=cifs`/`nfs`, `addr=` so
  Docker resolves the name, `file_mode/dir_mode=0777` so every container user can write) and the labels `matdock.managedBy` and `matdock.description`.
  A share is **tested before it is saved** (MatDock mounts a throwaway volume with these options in a helper, lists it and writes a file) and can be tested from the list.
- **The password** of a share is kept by Docker (its volume options, readable only by root on the host and by whoever has the Docker socket) and **never comes back**:
  MatDock answers `hasSmbPassword` and the options with `password=***`; a blank field keeps it (MatDock takes it from Docker). Commas are refused in user, password
  and domain (the mount options are separated by commas).
- **Changing a share** removes it and makes it again with the same name (Docker cannot change a volume), only while nothing uses it; the new settings are tested first.
  A volume on this machine keeps its settings (its data lies in it). **Removing** is for MatOS's own volumes only, never one a container uses or an app has chosen for a data
  folder; a share loses only the connection, its files stay on the share.
- **The files** are the file manager's ("The file manager" below); the old address `/Volumes/Files` leads there.
- **Safe paths, twice.** MatOS takes a path apart first (`VolumePaths.Normalize`: no `..`, no control character, no `:`, at most 1024 characters; a name is one segment).
  MatDock works in a throwaway helper with the volume at `/data` and checks again where a path **really** leads (`readlink -f`): the path itself for reading, the nearest
  folder that exists above it for writing; one that leaves `/data` through a symbolic link is refused (403). A link inside the volume is followed; deleting a link removes
  the link, never what it points to.

## The file manager

The owner (2026-11-30): *"A file manager is missing! A proper one!"* It is an app of the home screen (**Files**, `Pages/Files/Index`, css/files.css, js/files.js, `Core/Volumes/FileGroups`),
administrators only, and it opens in a window like every part of MatOS. Everything goes through `/api/files` (`Infrastructure/FileEndpoints`, `Core/Volumes/FileManagerService`)
and from there through MatDock (apiVersion 11, docs/ENGINES.md "The file manager"): MatOS never touches a file itself.

- **A file explorer** (the owner, 2026-12-02: *"it should be more like a file explorer on Windows or a Mac"*). It fills the window (the page is `Flush` and draws its
  own head; in `mv-in-window` it is edge to edge): the **toolbar** on top (back, forward, up; the path; the search; list or icons; a new folder, upload and a menu with
  the bin, the properties of the volume, a new volume and *Manage volumes*), the **places** at the left, the **status bar** at the bottom (what is there; with something
  chosen, how many and what can be done with them: download, copy to, move to, delete).
- **It opens on its start, never straight into a volume**: the recent folders (kept in this browser, `matos.files.recent`), then the volumes as places, in one of
  **two views** the person switches between (kept, `matos.files.by`):
  - **Apps**: a group per compose project (the label `com.docker.compose.project`, which MatDock answers as `stack`; never guessed from the name), named after its
    installed app (else after the project); MatOS's own volumes without a project (its local volumes and the shares) first as *MatOS*, the rest last. A volume's
    name loses its project only when it starts with it: `myapp_data` of the project `myapp` is `data` (`Core/Volumes/FileGroups`, pure, `FileGroupTests`). A group
    opens as a page of its own (`/Files?app=<key>`, the volumes of that app).
  - **Volumes**: every volume by its whole name, MatOS's own first.
  The search on the start keeps the places whose name (or app) has the text.
- **Where you are is an address** (`/Files`, `/Files?app=`, `/Files?volume=&path=`): js/files.js keeps it in the history of the browser (`pushState`), so back and
  forward (also Alt+←/→ and the back button of a window) go where an explorer would; up goes from a folder to its parent, from a volume to its group (Apps) or the start.
  The path is the view, the app, the volume (its short name) and the folders; each step is a link and a place to drop onto.
- **The places at the left**: Start, the switch of the views, the person's **favourites** (folders or volumes, kept in this browser, `matos.files.favs`: added by the
  menu of a folder or a volume, removed by their own menu), and the volumes of the view as the toolkit's tree (`mat-tree`: the groups of Apps open and close, the
  volume of where you are is marked). A volume's menu: open, add to favourites, properties (`Volumes/Details`), give to an app (`Volumes/Assign`).
- **The folder**: **a list** (the toolkit's table; a click on a heading sorts by name, modified, type or size, a second turns it round; folders first; the menu of the toolbar sorts too, in the icons and on a phone where the headings are hidden) **or icons**
  (`mat-gallery`, a picture shows itself), a search below the folder (MatDock's `find`, at most 500). Several are chosen by a click with Ctrl or Shift or by their checks.
- **On a phone** (and a narrow window) it is one column: the path and the search on lines of their own, the places slide in from the left behind their button and go
  again when one is chosen; the start shows the places one under the other.
- **Volumes are a part of Files** (the owner, 2026-12-02): the app *Volumes* left the home screen and the menu; its pages (`/Volumes`: the list, a new volume or
  share, one volume, give to an app) stay, reached from Files (the menu of the toolbar, *New volume* at the foot of the places, the menu of a volume) and from the
  settings' submenu of the home screen; their path starts at Files.
- **Upload**: files or whole folders dropped onto the folder (or onto a folder in it), or chosen. Each file goes up **in parts** of 16 MB (`PUT /api/files/upload`
  with the offset and the length of the file), each with its progress in the card *Uploads*: the first part starts the file under a name of its own
  (`.<name>.matos-upload`), MatDock adds the next ones to its end (`append`), the last one puts it in its place. A part out of step is refused and the file starts
  again. A name that is there is replaced only when the person says so. At most 64 GB a file.
- **Download** of a file as it is; several, or a folder, as a **zip** that MatDock makes as it streams (nothing is kept on a disk).
- **New folder, rename, copy and move**: by the menu, the bar, the keys (Ctrl+C, Ctrl+X, Ctrl+V, Ctrl+D duplicates) or by **dragging** onto a folder, a volume of the
  tree or a step of the path (Ctrl while dragging copies; to another volume is always a copy). A name that is taken gets a number (`photo (2).jpg`). Within a volume a
  move and a copy of files are done at once (the dialog *Copy to* names the app of each volume in the view Apps, *MatDrive › data*, so two apps' `data` never look alike); between volumes, and a copy of a folder, are a **job** (`JobKind.Files`, `FileJobs`): the page says so, follows the job's
  log and reads the folder again when it is done; Activity shows it too.
- **Delete**: in a volume of MatOS that can be written it goes to the **bin** (`FileBin`, the hidden folder `.matos-bin` at the top of the volume: each thing in a folder
  `<time>-<random>~<the folder it came from, base64url>`), which the button *Bin* shows: put back (where it came from, a name that is taken there gets a number, a folder
  that is gone is made again), delete for good, empty the bin (a job). A volume of an app has no bin (a folder the app does not know could confuse it): there a delete
  is **for good and asked for** first, and the page warns that the app may stop working. A read-only share shows no tool that writes.
- **Preview** (a dialog, with the one before and the next one): pictures up to 25 MB, texts (the first 512 KB), PDFs (the browser's viewer), videos and sounds (they
  seek: MatOS passes a `Range` on to MatDock). A file is served inline only when the browser shows it by itself (`VolumePaths.InlineType`), with `nosniff` and a
  `Content-Security-Policy` that allows nothing else (`sandbox` but for a PDF, whose viewer a sandbox stops); every other file is an attachment.
- **The menu of a right click** (also Shift+F10 and the menu key): open, download, rename, copy to, move to, duplicate, add to favourites (a folder), copy the path, delete; on the empty folder: new
  folder, upload, paste, choose all, add to favourites, reload. **Keys**: the arrows, Home, End, Enter opens, Backspace or Alt+Up goes up, Space chooses, Ctrl+A, Delete, F2, F5, Escape,
  `/` searches, Alt+← and Alt+→ go back and forward.
- **The rules**: every path is taken apart by `VolumePaths` (no `..`, no control character, no `:`) and never reaches into the bin except through its own calls;
  MatDock checks it again where the files are. Every change carries the anti-forgery token of the page.
- **More than one computer** ("Nodes" above): with nodes the places start with *Computers* (`[data-fm-computers]`, *This machine* first), each a page of its own
  (`/Files?node=<id>`, `data-node` on the explorer); js/files.js adds `node` to every call and every address and keeps the recent folders and favourites per
  computer; the path starts with the node's name. *Copy to* shows only the volumes of that computer and says files do not go from one computer to another.

## Networks

The owner (2026-12-04): *"networks should be manageable - which app can see which - by default everything in one network - but adjustable"*. Decided with him the same
day: **groups and an own network** (each app is on *All apps*, the shared network as before and the default, and/or *Only the system*, a network of its own, and/or
one or more named **groups** like *Media*; the parts of the system join by themselves where they are needed), **MatDock makes the networks** (its networks API,
apiVersion 14, `managedBy: matos`, docs/ENGINES.md), and the choice is also in the card *Before you install* of the store.

- **What it can and cannot do.** Docker cannot allow or forbid single pairs inside one network: *who sees whom* is *who shares a network*. An app on two networks
  reaches both. It governs only the **direct** way from container to container: what an app publishes on a port of this machine and its address under the domain stay
  reachable for every container that can reach the host or the internet (the pages say so plainly). The databases and workers of an app stay on its project's own
  `default` network as always; only its web service and its `shared` services (docs/CATALOG.md) join the networks of its choice.
- **The choice** is the hidden variable `MATOS_NETWORKS` of the app (`AppNetworks`: `all`, `own`, `g:<group>`, separated by commas), kept with its variables like
  `MATOS_MOUNTS`, and only when it is not *All apps*: missing or empty is `all`, so every app installed before keeps exactly its networks and its compose file stays
  **byte for byte** what it was (`NetworkTests`, a golden file of the renderer of before), and no container is re-created for it. An engine (`core`) is always on
  *All apps*. **An app on another node** (owner, 2026-12-09: *"close all four"*) has the same choice, on its node: *All apps* is the network `matos` of that node,
  which the apps there share, *Only the system* its own network there, a group the network of the group there (a group spans no two computers: the apps of a group on
  two nodes do not see each other directly). MatOS makes them through MatDock with `?environment=` (`NetworkService.EnsureOnNodeAsync`; Docker of the node chooses
  the subnet, the pool only when it has none left) and joins none of them, nor do the parts of the system: they run on this machine and reach the app at the address
  of its node and its port. An app on a node deployed before (or while MatDock cannot make networks) is on the network of its own project; the tab says *Not applied
  yet* until it is deployed again. A network of MatOS on a node that no app there uses any more goes after an uninstall or a move (`CleanUpNodeAsync`; the shared one stays).
- **The names:** *All apps* is the shared network of the install (`matos`, `mattiverse` on a renamed one: `MatOSOptions.NetworkName`), an app's own network
  `<ProjectPrefix>-own-<slug>`, a group's `<ProjectPrefix>-net-<id>` (`NetworkNaming`). The groups are kept in `config/system.json` (`SystemConfig.Networks.Groups`: id
  = the slug of the name, the name people read, the Docker network, its subnet). Addresses between apps stay the container names `<prefix>-<slug>-<service>`, never bare
  service names (compose registers those on every network, and `web` would be many apps).
- **The hub rule** (`AppNetworks.Plan`, pure and tested): an app joins the networks of its choice; a **provider** also joins every network every app on this machine
  that is bound to it chose (the stored bindings of `BindingBroker`: `identity.oidc`, `mail.smtp`, `ai.openai`, `web.route` to the proxy ...), and a **reverse proxy**
  (role `proxy`) those of every app with a page. So Matcad's Caddy, MatIdentity (both ways: the app asks it, it calls the app's back-channel logout), MatSMTP (its SMTP
  port is reached only in Docker) and MatAi follow the apps that use them, and no code names an app. The rule does not ask whether the provider is an engine: a store app
  that provides something (MatCMS Cloud's `cms.cloud`) joins the own network of an app that uses it too, and the pages say so (*Only the system* names "an app that
  provides something it uses"). Only the consumer's own choice is followed, not what its providers joined. An engine (`core`) is on *All apps* in the plan whatever its
  variable says (a choice that reached it through the MCP tools); `PrepareInstallAsync` refuses such a choice anyway, as it checks every choice of an install
  (an engine, groups that exist, MatDock able to make networks). **MatOS itself** is on every network it manages (`NetworkPlan.Self`: the shared one, the own networks, every group): it reaches every app (its `/api`, the
  engines, the frame probe) and every app reaches its `notify`, `/mcp` and back-channel addresses. It joins through MatDock (`POST /networks/{name}/connect`), else Docker
  directly (`DockerService.ConnectSelfAsync`), and again at every start (`DockerStartupService`; the self-update keeps every network of its container anyway).
- **The compose file** (`ComposeRenderer`, `networks`): with the default the web service and the `shared` services are on `[default, <shared>]` and the file declares
  the shared network `external: true`, as always. Otherwise they are on `default` plus each network of the plan, each declared `external: true` under its own name.
  An entry that names the shared network itself follows the plan too: without *All apps* its services leave it, and it counts when the deployed file is compared (`NetworksIn`).
  `AppService.BuildSpecAsync` asks `NetworkService.ForDeployAsync`: the networks of the plan, the missing ones made through MatDock first (MatOS's mark, a subnet of the
  pool) and MatOS attached; without MatDock's networks the app is deployed on *All apps* and the log says why. Every deploy (install, update, redeploy, a move back to this
  machine) renders it so.
- **The subnets:** `MatOS__NetworkSubnets` (a range of /16 to /24) gives every network MatOS makes the first free /24 of it that no network of this machine overlaps
  (`SubnetPool`); without it Docker chooses, which fails on a machine whose default address pools are used up (the development PC: give the dev stack a range).
- **Applying a change** is a job (`JobKind.Network`, `AppJobs.Networks`, `AppService.RunNetworksAsync`, the log in plain words): the networks that are missing are
  made and MatOS joins them, the providers and proxies whose networks change are deployed again first (read from their stacks in the engine, `AppNetworks.Deployed`,
  so nothing is deployed that is right already), then the app, and last an own network nothing uses any more is removed (`CleanUpAsync`: only with MatOS's mark,
  MatOS leaves it first, never while another container is on it; the removal sends the mark MatDock listed, so a refusal names its real reason). **All or nothing:**
  a provider the app needs on its networks that cannot follow (`NetworkPlan.NeededBy`) stops the job before the app is moved, an app that did not land on its
  networks (MatDock stopped answering, the deploy fell back to *All apps*) fails it, and either way the choice of before (`AppJobs.Networks(app, previous)`) is put
  back and deployed again, so no later deploy applies a choice that never worked. A stack that cannot be read is deployed anyway when the plan puts the app on more
  than *All apps* (the deploy renders from the plan), with a warning in the log.
- **The providers follow wherever bindings change**, not only for the app that chose: `RedeployAsync` (behind `ConnectBindingsAsync` after an install or an update,
  `ConnectAllBindingsAsync`, `ReconnectAsync` after an uninstall) first deploys again every provider whose networks are not those of the plan, then the consumers with
  their new addresses; so does `RunRedeployAsync` (the data folders), the install (`FollowNetworksAsync`) and a move (`RunMoveAsync`: back on this machine they join the
  app's networks again, to a node they leave them and its own network goes; the choice rests while it is there). Nothing of it runs while every app is on *All apps*
  (`NetworkPlan.HasChoices`). When MatDock does not answer it is asked once more after a moment; still not, the log says the parts of the system could not follow.
  After an uninstall they leave its networks and its own network goes. A stack that was changed by hand in MatDock is overwritten by the redeploy: the tab and the log warn.
- **What runs, not only what is planned:** the tab Network and Settings, Networks read the stacks of the apps with a choice (`AppService.DeployedNetworksAsync`) and say
  *Not applied yet* when an app is not deployed on the networks they show. *Before you install* refuses a choice MatDock cannot make at that moment instead of
  installing the app on *All apps* unasked.
- **The pages.** *Before you install* has the fieldset *Network* (`_NetworkChoice`: All apps ticked, Only the system, each group; at least one; hidden when another
  node is chosen it says these are networks of that node; only with MatDock apiVersion 14). The page of an app has the tab **Network** (an administrator's): its networks and why it is on each (its choice, or
  *for* the apps that use it), *It can reach* (MatOS and the apps that share a network with it; on a node the apps of that node only), the same boxes and *Save* (the job), the note of an engine, of a node app
  and of a hand-changed stack. **Settings, Networks** (`Pages/Settings/Networks`, in `_SettingsTabs`, the View menu and the menu) lists *All apps*, the groups and the own
  networks with their apps and subnets (the toolbar, the pager, *New group*), *Who sees whom*, and says plainly what isolation covers; a group is made, renamed and removed
  on `Settings/NetworkEdit` (removed only while no app is in it and nothing but MatOS is on its network; the network goes only with MatOS's mark). The audit log names
  `network.create`, `network.change`, `network.delete` and the job `app.networks`.
- **Left as it is:** the App Builder's smoke test still runs its throwaway containers on the shared network (`BuilderSmoke`); the network of the dev stack itself and its
  apps are never changed by the tests.

## How a long task runs

Nothing slow runs inside a web request. The page validates and records, then queues a **job** (`Job` table): a single
background worker runs jobs one after the other (Docker operations on one host must not overlap), keeps the output in
memory while it runs (the page polls `/api/jobs/<id>/log`) and writes it to the database every few seconds and at the end.
A job that was running when the container stopped is marked failed on the next start, and so are the apps that were
being installed.

**The queue never gets stuck** (the owner, 2026-12-03: four tasks were queued and none of them ran any more). It did when a lane of `JobRunnerService` ended
by an error *around* a job (the database busy when the job was marked running, the final write, the log's flush): the lane's loop ended for good, the other
lane kept the worker alive, and everything queued after it waited forever. Now (`Core/Jobs/JobRunnerService.cs`, `JobRunnerTests`):
- **An error around a job fails that job, never the lane**: it is caught per job, logged and the job ended as failed (*MatOS could not run this task: ...*) as
  far as the database lets it; the writes are tried again while SQLite is busy (`Data/DbBusy`). A lane that ends anyway starts again after a moment, and the
  clean-up after a restart (`RecoverInterruptedAsync`) failing does not keep the lanes from running. That clean-up finds what an earlier MatOS left by who
  holds it, never by the clock (a computer may come up with its clock behind): every job that waits or runs and whose work is not here was the earlier one's;
  so are the apps and the builder's rows no job of this process holds (an app only by a job that owns its state). Job writes under way are waited for
  first (`JobQueue.BeginSave`/`SavedAsync`), so a row saved a moment before its work is handed over is kept.
- **A time limit per job** (`JobLimits`): an hour by default; 30 minutes to start, stop or restart an app; 2 hours to install, remove or redeploy one (images,
  a backup first); 3 hours for a build of the App Builder; 6 hours for updates (*Update all* and the night: every app, this computer, MatOS); 12 hours to copy
  data (backup, restore, move, volume, files). A job over its limit is cancelled and fails with *Took longer than 2 h: stopped.*
- **Cancel** (an administrator, on Activity: the list and a job's page, behind a question; `JobService.CancelAsync`, the audit log `job.cancel`): a job that
  waits never runs and its work is dropped (*Cancelled by <person> before it started.*); a job that runs has its `JobContext.Cancellation` cancelled and ends
  as *Cancelled by <person>.* (the work honours the token: every engine call, `docker` and `Task.Delay` take it). A row that says waiting or running while this
  MatOS runs nothing of it is ended at once. What a cancelled or stopped job leaves is not left in progress (`JobService.SettleAsync`): its app is failed
  (Retry or Remove) only when the job owns the app's state (an install; once it ran, an uninstall or a restore: a cancelled backup of an app another job
  restores leaves the app alone); the App Builder's version or answer of the job is failed, also when the job had not written its id yet (the builder
  writes it when the job starts; `BuilderLive` knows the app of every job of its lane), and the app is no longer held by the job (`BuilderLive.Release`). Work that does not stop within half a minute is
  left behind (it ends on its own; its scope goes when it does) and the lane goes on. Activity shows a cancelled job as *Cancelled*, not as an error.
- **Activity makes a stuck queue visible**: on top what runs now, whatever page of the list it is on, with how long it has run, when it last wrote to its log
  and how many wait behind it (`JobProgress`, the lanes and the last write are known in memory: `JobQueue`, `JobLogStore.LastWrite`); a waiting row says
  where it is in the line. The list reads those parts again every few seconds while something waits or runs (`data-live`, not while a question is open), a
  job's page through its log's poll (`facts` of `/api/jobs/<id>/log`).
- **Checked** with a task that only waits: in Development `POST /api/jobs/simulate?seconds=<n>&title=<words>` (`tests/e2e/run.js`, `MATOS_E2E_ONLY=jobs`).

## Logging

Owner's request (2026-12-02): "Wir müssen das ganze Logging deutlich ausbauen." What MatOS does is kept, can be searched, and is never a place where a secret ends up.

- **The kept log.** Besides the console, every `ILogger` line goes through `MatOSLoggerProvider` (`Core/Logging`) into `LogSink`, a bounded channel. Lines are dropped and counted
  when the writer falls behind; nothing in a request waits for the log. `LogWriter` (a hosted service, the first of the workers) writes the lines in batches into a SQLite file of their own,
  `/data/logs/matos-log.db` (`LogStore`, plain SQL in WAL mode, tables `LogEntry` and `AuditEntry`, the time as milliseconds since 1970). The log lives apart from `matos.db`, so a busy log neither grows
  nor locks the database of MatOS. Its rows are written once and never changed, so they don't follow the database conventions (no `CreateDate`/`UpdateState`, no EF entity).
- **Scopes.** A line keeps where it happened: `RequestId` (ASP.NET Core's scope of a request; the error page shows it), `User` (`RequestLogMiddleware`), `App` and `JobId` (the job runner opens
  a scope for its work), and `Target` (the engine or host a call went to). `LogScope` reads them from the scopes and from the line's own values, so a template property `{App}` puts a line on that app's log.
- **Areas.** `LogAreas.Of(category)` gives each logger category one area (apps, engines, calls, jobs, backups, updates, people, the network, the cloud, the Builder ...). The Logs page filters by area,
  and each area can have a level of its own.
- **Levels.** `SystemConfig.Logging` (`LogSettings`) holds the general level (Information), a level per area, and how long things are kept: the log 14 days, the audit log 365 days, finished jobs 90 days,
  and at most 200 MB of log. `LogLevels` (a singleton without dependencies, so the logger can have it) applies them when MatOS starts and whenever they are saved. No restart is needed. The categories of the
  framework (`Microsoft.*`, `System.*`, the MCP SDK) keep only warnings unless their area asks for more. The console keeps the levels of `appsettings.json`.
- **No secrets.** `LogRedactor` masks the values of names that sound secret (`password`, `token`, `api_key`, `secret`, `authorization`, `cookie` ...: `name=value`, `name: value`, `"name": "value"`,
  `name='value'`), Bearer and Basic credentials, the password in an address, JSON web tokens, private keys and the token of a shared link (`/s/<token>`; the line of a request
  names the route `/s/{token}` anyway). It also masks every value MatOS ever protected or unprotected (`LogSecrets`, fed by
  `DataProtectionSecretProtector`: the variables of the apps, the keys of the engines). The redaction applies to the kept log, to the console (`RedactingConsoleFormatter`, one line per entry) and to the log of every job
  (`JobLogStore.Append`). Code still never writes a secret into a message on purpose. The patterns run on text anyone can send, so none may take long: every run is
  bounded, a name is one bounded word that counts only when `=` or `:` follows (whether it sounds secret is decided after the match, so a harmless pair never hides a
  secret in its value), a message is cut before it is checked, and each pattern has a timeout: a text that still takes too long is left out, not written unchecked.
- **Every call.** `OutboundLogHandler` sits on every client of the HTTP client factory: the target (an engine names itself through `OutboundLogHandler.TargetOption`, else the host), the method, the path
  without its query, the status and the time. It never logs a header or a body. A change is Information, a read Debug (pages ask MatDock all the time), a read that finds nothing or is slow Information,
  a failure Warning. Each request to MatOS gets a line too: a change Information, a read Debug, an error of the server Error.
- **The audit log: who did what.** `AuditLog` writes an entry at once (not in a batch) with the person, their address, how they came (a page, the API, MCP, or MatOS itself), the action (`app.install`;
  `AuditActions` has the words), the target, a detail and the outcome. Three sources:
  - every job queued (`JobService.EnqueueAsync`: installs, updates, removals, backups, restores, moves, builds, fetches);
  - the pages for what is not a job: sign-in and sign-out (also a failed sign-in, with the name tried), access tokens, people, groups and access, accounts of MatOS, the general settings, sources,
    nodes, volumes, the App Builder, the settings of the log and its download;
  - a refused MCP tool call (`MatOSTools.Refuse`).

  Failed sign-ins come from anyone: `FailedSignInThrottle` lets at most 3 a minute per name and address and 20 in all reach the audit log (the next entry says how
  many were left out), and the cleaning keeps at most 10,000 of them.

  Any other change a person makes through a page or the API gets a general entry from `RequestLogMiddleware` (`AuditRules`: the page and its handler, a few harmless values of the query, the status).
  A person's own look and arrangement, push, the bell and what apps report are left out. A request that wrote its own entry gets no general one.
- **The Logs page** (`/Settings/Logs`, a tab of the settings, in a window too): the log (search, filters for level, area and time, a line opened in full with its scope and the ways to the request, the
  job and the app, the download of what is shown as text or JSON lines), the audit log (search, filters for kind, outcome and time, downloaded as text), and the settings. The page of an app shows,
  under the log of its containers (those come from MatDock), what MatOS logged of it and who did what to it (`Apps/_AppActivity`, administrators only).
- **Cleaning.** Once a day (and when the settings are saved) `LogWriter` removes what the settings no longer keep: lines, audit entries, and finished jobs that no app source or version of the App Builder
  points at. The size is the database file after a checkpoint of its write-ahead log; while it is larger than allowed, the oldest tenth of the lines goes and the file is
  compacted (VACUUM, then `wal_checkpoint(TRUNCATE)`; `journal_size_limit` keeps the WAL small). Saving the settings cleans in the background, so the save never waits for it.

## Authentication and roles

- Local accounts, passwords with PBKDF2 (210,000 iterations) and a constant-time comparison; the sign-in does not reveal
  whether a user exists.
- A **session** is a row in `UserSession` (a `Token` UUID in the cookie). Sessions live in SQLite on the volume and the
  Data Protection keys are persisted next to it, so **sessions survive a container restart**.
- Roles: `Admin`, `User`, `Anonymous`. Anonymous is not an account: it is the visitor of a **shared link**
  (`/s/<token>`), which shows one app. Pages are secure by default (`FallbackPolicy` requires a user); the
  admin pages are listed in `Program.cs`.
- Microsoft Entra ID: the sign-in is isolated in `AuthService` and `SessionService`; adding an OpenID Connect scheme
  next to the cookie and mapping the claims to `User` is the planned step.
- The engines' API keys are generated by MatOS when it installs them, stored with the app's variables (protected) and sent as `X-Api-Key`.
  An engine without a key answers `503`, so its API is never open.

## MCP

An AI client (Claude Desktop, Claude Code, any client of the Model Context Protocol) operates MatOS through **`/mcp`**: Streamable HTTP, stateless,
built with the official C# SDK (`ModelContextProtocol.AspNetCore`, `Infrastructure/McpEndpoint.cs`). It is a second door to the same services, not a new
path to Docker or the engines.

- **Signed in by a personal access token**, never by the cookie (so a web page cannot call it with the person's session). A person makes tokens for
  themself under *Account, Access tokens* (`Pages/Account/Tokens`, `TokenAdd`): a name and a lifetime of 7, 30, 90 or 365 days, at most 20 at a time.
  The secret (`mos_` and 256 random bits, base64url) is shown once, in the answer to the form itself (not redirected, so it is in no TempData cookie),
  with the lines for Claude Code and Claude Desktop. The table `AccessToken` keeps its SHA-256 (`SecretHash`; a random secret needs no slow hash), the
  first characters (`Hint`), the person, `ExpiresAt` and the last use (`LastUsedAt`, `LastUsedFrom`, written at most once a minute); `Token` is the UUID
  key the pages use. Revoking is a soft delete and stops the token at once. `AccessTokenService` (Core/Auth) does all of it; `McpTokenHandler` reads
  `Authorization: Bearer` and answers a plain `401` with `WWW-Authenticate: Bearer` (not the page of the status code).
- **The token acts as its person with the role they have at the time of the call**: a person who is deactivated, loses the role Admin, or must change
  their password first, loses it on the next call too.
- **The same rules as the pages** (`Core/Mcp/McpRules.cs`, pure): an administrator may use every tool; a user may only call `whoami`, `list_notifications`,
  `list_apps` and `get_app`, and sees only the apps MatIdentity lets them use (as the page Apps) and only their own notifications. An engine is never uninstalled (only a failed install of it).
- **The tools** (`Mcp/MatOSTools.cs`) call the services the pages use. Reading: `whoami`, `list_notifications`, `list_apps`, `get_app`, `search_store`, `list_jobs`,
  `get_job`, `list_backups`, `list_backup_plans`, `get_tasks`, `list_volumes` (also of a node), `list_nodes`, `list_engines`, `get_update_state`. Changing: `install_app`
  (optional `node`), `start_app`, `stop_app`, `restart_app`, `update_app`, `uninstall_app`, `move_app`, `backup_app`, `restore_backup`, `check_for_updates`. Long work is a job as
  everywhere (`AppJobs.*`): the tool answers at once with the job id and the client follows it with `get_job` (the log from an offset on). The operating
  system of the nodes: `get_update_state` lists each node's state (`nodes`, with an optional `node` only that one's) and `check_for_updates` takes an optional
  `node` (its id) beside `thisComputer`; a node that is offline is not asked. There is no tool that installs or restarts a computer.
- **Nodes** ("Nodes" above): a tool names a node by its id or its name from `list_nodes`, and this machine as *This machine* (`McpRules.FindNode`); one that is
  unknown, switched off or not online is refused (`McpRules.NodeProblem`). `install_app` with `node` is refused for an engine and for an app whose image is only on
  this machine (`AppService.LocalOnly`), as the install form; `move_app` is the job of *Move* (`AppJobs.Move`) with the same refusals as the page (`CannotMove`,
  the volumes of its choice).
- **Destructive tools** (`uninstall_app`, `move_app`, `restore_backup`) carry the annotation `destructiveHint` and run only with `confirm: true`; without it they
  answer what they would do and that the person must be asked first. Every tool says `readOnlyHint` or `destructiveHint`; `McpTests` checks the source.
- A refusal is an error of the tool (`McpException`), with its reason in plain words; the server's instructions tell the client how to go about it
  (start with `whoami` and `list_apps`, follow jobs, ask before `confirm`).
- **MatAi's agents without a typed token: `ai.tools`** (since 2026-11-29; MatDesign docs/PLATFORM.md "ai.tools"). MatAi provides the capability `ai.tools`: a
  binding is an MCP server in its vault, its token a key MatAi makes. MatOS is the consumer itself, like it is the provider of `notify` (`Integrations/ToolsLink.cs`):
  when an app whose `/api` provides `ai.tools` is installed or updated, the broker (`BindingBroker.ConnectAsync`) binds the consumer `matos` at it, with
  MatOS's address on the shared network (`http://<container>:<port>`, for a provider on another node MatOS's public address) and the parameter `path: /mcp`.
  MatOS keeps only the provider and the **SHA-256 of the key** (`SystemConfig.AiTools`); a rebind that does not show the key again keeps it, one that finds no
  hash asks for a new key. Uninstalling the provider (`DisconnectAsync`), or a version that no longer offers it, removes the binding. One provider at a time:
  the first one keeps it while it is installed.
  - `McpTokenHandler` takes a bearer that is not a personal access token (`mos_`) as that key (fixed-time against the hash): the caller is **an administrator
    that is no person** (the name of the provider, no user id, so `list_notifications` refuses) with the claim `matos:ai-tools` (`McpRules.ApprovingCallerClaim`).
  - **No second confirmation:** MatAi asks a person before every tool that says `destructiveHint` (an agent's allowed list cannot change that), so for this caller
    `McpRules.ConfirmProblem` passes without `confirm: true`; every other token still needs it. That is why the annotations of the tools must be right (`McpTests`).
  - The binding gives no agent anything: an administrator of MatAi grants the credential `matos` to the agents that may use MatOS's tools; the person behind each
    call is in MatAi's tool log.

## The interface for apps

The app MatOS for iPhone and iPad (repo `Real-TTX/MatOSMobile`) talks to **`/api/apps/v1`** (`Infrastructure/AppApi.cs`): a third door to the services the pages use,
beside the pages (cookie) and `/mcp` (access token). The other `/api` addresses stay what they are, helpers of the pages behind the cookie and the anti-forgery token.

- **The sign-in of devices is the one all Mat apps share**, a copy of MatDesign's `src/MatPlatform` in `src/MatOS.Web/MatPlatform` (only the three files it needs;
  `matplatform.version` has their version and hashes; **never edit the copies**, CODE-03). `POST device/start` gives a code, the app opens `/Account/Devices?code=…` in
  the browser, the person signs in there as always (MatIdentity, a second step), compares the code and allows the device; the app polls and gets its key (`mdk_…`) once.
  The table `UserDevice` keeps the SHA-256 (`UserDeviceStore`). *Account, Devices* lists the devices and disconnects them.
- **The key is good only below `/api/apps/v1`**, the cookie never is. A device acts with the role its person has at each request; one who is switched off or must
  change their password has no device that works.
- **All devices of a person end** (`DeviceRevocation`) with a new password (their own or one an administrator sets), when their account is switched off, and when MatIdentity
  says they signed out everywhere (back-channel logout without a session). What was allowed a moment before and not fetched yet ends too.
- **What it has.** For everyone: `GET` (who answers, without a sign-in), `me`, `home` (the icons in the order of the person's home screen, `Support/AppHome.cs`), `apps/{id}`,
  `apps/{id}/icon`, `notifications`, `POST notifications/read|clear|restore`. For an administrator: `system`, `jobs`, `jobs/{id}?offset=`, `POST apps/{id}/start|stop|restart|update|backup`
  (answers with the job; an update makes its backup first).
- **The parts of MatOS** (`level` 2, administrators only): `home.parts` names what the home screen of a phone shows beside the apps (`AppApi.Parts`: `store`, `backups`, `files`, `builder`,
  `tasks`, `people`, `activity`, `settings`), in the words and the order of the web; a part with a `page` is one of the browser (only the settings). Each has its file, `AppApi.Backups.cs`
  (`backups…`: tasks, runs, a backup, restore, the plan of every night), `AppApi.Files.cs` (`files…`: volumes, folders, text, pictures, upload in parts, the bin), `AppApi.Tasks.cs` (`tasks…`:
  the board of the Task Manager with its last minutes, start/stop/restart of an app or a container, a container's log), `AppApi.Builder.cs` (`builder…`: the conversation as `turns`, `live`
  while the AI works, send, answer, use, apply, install, remove), `AppApi.Store.cs` (`store…`: the shelves, an app, its pictures, the install) and `AppApi.People.cs` (`people…`: persons,
  groups, access; what MatIdentity says when it refuses comes back as 502 with its sentence).
- **The pages and the interface share what they change**, so a rule stands in one place: `BackupRestores`, `TaskCommands`, `PeopleCommands`, `StoreApps` (`src/MatOS.Web/Support`). What takes
  longer than a request is a job (`AppJobs`), and the answer names it. A password is never set over the interface: a new person gets the invitation by mail.
- What stays in the browser: the settings, the address and the networks, the place of an app's data (`page` in `store/app`), the files and settings of a built app.
- **A handler that takes `PlatformClient` marks it `[FromServices]`**: it has a method `BindAsync`, which a minimal API takes for its own way to read a parameter, and MatOS does not start
  (`AppApiPartsTests` watches over it).
- **The same rules as the pages**: a user sees the apps MatIdentity lets them use and their own notifications. An engine is not stopped from the phone (`AppApi.Refusal`):
  without MatDock or the proxy the phone may not reach MatOS again to start it. One command at a time per app.
- Every refusal is JSON with a sentence (`{"message": "…"}`), also before the first start (`503`) and for an unknown address (`404`), never a page or a redirect. Times are UTC.
- `level` in `me` says what this MatOS can do: raise `AppApi.Level` when something is added. Fields are only ever added; an app in the store is older than the server.

## Notifications

MatOS is the **hub of the notifications** (built 2026-11-29, `Core/Notifications`): what MatOS has to tell, and what any Mat app wants to tell a person, comes to
one place, is kept per person, and goes out by the channels each person chooses. Mail always goes through MatSMTP, push goes straight to the browser; neither needs
MatOS Services.

- **The hub** (`NotificationHub`): a raise names a kind, a severity (`info`, `success`, `warning`, `error`), a title, a text, a link (a path of MatOS or an http(s)
  address; nothing else is kept) and a dedupe key, and whom it is for: the administrators (the default), everyone, or one person. It makes one row per person it reaches
  (table `Notification`: read, resolved, cleared and the delivery are that person's). **Admin-only kinds go to administrators only**: every kind of MatOS's own is one,
  and a user gets an app's notification only when the app says `everyone` or names them.
- **Dedupe** (`NotificationRules.Decide`, pure): a raise with the same source and key goes into the open row (it counts once more and moves up, quietly). It is unread
  again and goes out once more when it was read a day ago or it is worse now. A row the person cleared keeps the key quiet for a day unless it gets worse, so "the app is
  still down" is no new notification every five minutes. When the source says it is over (`ResolveAsync`: the app runs again), the row shows as resolved and the next
  raise is a new one. A raise without a key is never merged.
- **The rules of a person** (`NotificationPreferences`, the JSON in `User.NotificationSettings`; *Account, Notifications*): for each channel (the list, mail, push)
  the kinds it takes and from which severity on; what the list does not take does not reach the person at all. Quiet hours (by the clock of this machine) hold mail and
  push, the list still gets everything, and errors may come through. The defaults: everything in the list, warnings and errors by mail and push. A test notification
  and a test mail are buttons there; the test mail is handed to MatSMTP at once and the page says what MatSMTP answered.
- **The channels.** The *list* is the notification center (below). *Mail* through MatSMTP ("MatSMTP, the mail relay"). *Push*: Web Push without a library (`WebPush.cs`): a VAPID key pair (P-256)
  made once and kept protected (`ProtectedSecrets["vapid"]`), the message encrypted for each browser (RFC 8291 `aes128gcm`; the RFC's example is a unit test)
  and signed (RFC 8292, ES256). A browser subscribes on *Account, Notifications* (`js/notifications.js`, the service worker `/sw.js` that only shows the message
  and opens its link); table `PushSubscription`, one row per browser; a push service that answers 404/410 has forgotten it and the row goes, so does one that
  failed five times. **Push is offered only when MatOS is opened on https** (its own domain or the free address): browsers subscribe nowhere else. Mail and push
  are sent by `NotificationDelivery` (a hosted service reading `NotificationQueue`), never in the request of the raise; MatSMTP queues and retries itself.
- **The notification center** (reworked 2026-12-02: like the one of a phone or a Mac). **The bell** in the status bar of the home screen (`data-os-notify`) opens a
  panel (`#os-notify` in `_Launcher`, `js/os-notify.js`, `css/os-notify.css` with the `--os-*` colours only) that slides in from the right below the status bar,
  beside the windows (not modal: a click beside it or Tab out of it closes it); on a phone (no status bar) it is a modal sheet that fills the screen (`aria-modal`,
  the focus kept in it), opened by the tile of the panel MatOS or by pulling down from the top edge (below the inset of a notch), closed by its X, a swipe up on its
  grip, Escape and Back. It takes a step in the history like the panel MatOS; what it opens over (the drawer, the panel MatOS) hands its step over instead of going
  back (`MatOSOs.closeOverlays`), `os.js` asks `MatOSNotify.back()` on `popstate` after the drawer's own step, and a reload with it open gives the step back.
  `os-notify.js` keeps the number on the bell and on the app MatOS (every 30 seconds while the tab is seen, after each page in a window, after every change in the
  panel: the home screen never reloads for it). **The list** is grouped by the source (MatOS or an app, its icon of the catalog, else its initials), newest first,
  with the time in words; a group of more than one is a **stack** that a tap opens (*Show less* closes it). **A card**: a tap opens its link (a path of MatOS in a
  window, `data-window`; an address in a new tab) and marks it read; **a swipe to the right** marks it read or unread; **a swipe to the left** shows *Delete*, **a
  long one** (past half the card, or fast) deletes at once; on a stack the swipes act on the group. The same without gestures: the buttons of a card (on hover and
  keyboard focus, hidden by a clip so Tab and a screen reader reach them; the time keeps their room) and the keys (Delete, R, the arrows, Escape; every key pressed
  in the panel stays there, no shortcut of the home screen behind it). When the card or button with the focus goes, the focus goes to the next card (with nothing
  left, to *Undo*). On top *Mark all as read* and *Clear all*, each group has its *Clear*, and the filter *All*/*Unread*. **Nothing asks first**: every delete
  shows a toast with *Undo*, said through the live region with its key (U or Ctrl+Z). Empty: "No notifications, you are all caught up".
  `prefers-reduced-motion` drops the slides. The changes go to the server one after the other (and are tried again while SQLite is busy, `Data/DbBusy`); a list
  asked for before the last change is dropped, a list that changes nothing redraws only the times, and a new one waits while a card is swiped or open.
  **The page** `/Notifications` stays for a window and the classic view (MatUi): grouped by app, each row a sliding row of the toolkit (`mat-item--sliding`: to
  the right Read/Unread, to the left Delete, its More button and the arrow keys; the options submit small forms by their `form` attribute, so it needs no script
  of its own), a group read or cleared as it is shown (its rows' ids: the search, the filter and the page leave the others alone), *Clear all*, and after a clear
  an alert with *Undo*. **The API** of the person's own (the anti-forgery token; each answers `CenterAnswer` `{ changed, unread, undo }`): `GET
  /api/notifications` (`limit` up to 100, `show=unread`; each item with `app`, its source, and `icon`), `POST /api/notifications/{id}/read` and `/{id}/unread`,
  `POST /api/notifications/read` (all, or `?source=` a group), `DELETE /api/notifications/{id}`, `POST /api/notifications/clear` (all or `?source=`) and `POST
  /api/notifications/restore` `{ undo }`. A clear is the soft delete of the conventions (`ClearedAt` and `UpdateState` 0; read stays as it was), and every row of
  one clear has the same `ClearedAt`: that time is the **undo token** (`NotificationRules.UndoToken`), so an undo names no rows and brings back a Clear all of any
  size (`NotificationHub.RestoreAsync`, within `NotificationRules.UndoWithin`, ten minutes, only the person's own); the page keeps only the token in TempData. A
  clear of a group or of all is an entry of the audit log (`notifications.clear`); reading is not (a person's own housekeeping, like the bell: `AuditRules`
  ignores `/api/notifications`), the log has a line for each.
- **MatOS's own notifications** (`SystemSignals`, run by `NotificationWatcher` every five minutes; the keys are stable so a look merges): a backup that failed in the
  last day (`backup:<id>`, MatDock's and MatOS's own through `BackupHub`), a newer MatOS (`update.matos:<digest>`, resolved once it is installed), updates of this
  computer and of each node (`update.host`, `update.host:<node id>`; one per computer, the most important first: a failed install (error), security updates, a
  restart that is needed (warning), updates that wait (info); the words name the node, *The node vm1 has security updates*; a computer MatOS cannot ask now, a
  node offline, keeps what was told; `SystemSignals.HostUpdateSignal`, pure), MatOS updated itself (the helper's report), the night's automatic updates (raised by `AutoUpdate` at the end, success or error), an app or
  engine down (`app.down:<slug>`: no containers or a broken one, two looks in a row, not while a job works on it; one a person stopped is not down; an engine is an
  error), the apps reached only at home (`reach`), a certificate Matcad warns about (its platform state `certificateExpiry`/`certificateErrors` at warn or error), a node
  MatDock cannot reach (`node.down:<id>`, two looks), the DNS records Matddns could not update (`dns.records`, kind `dns`, an error: one for all of them, naming
  each record with the provider's reason, `lastError` of its rule, `SystemSignals.DnsRecordsSignal`; only rules marked `managedBy: matos`), and a zone whose TTL
  Matddns read above an hour (`dns.ttl:<zone>`, a warning: set 300 seconds, for Netcup in its CCP; `SystemSignals.ZoneTtlSignals`; Matddns apiVersion 2). Each
  resolves when it is over.
- **The apps: capability `notify`** (MatDesign docs/PLATFORM.md "`notify`"). MatOS is the provider, like `shell.embed`: an app that consumes it (its catalog entry or its
  `/api`) gets `MATOS_NOTIFY_URL` (MatOS on the shared network, `http://<container>:8030/api/notify`; for an app on another node the public address of MatOS, or
  nothing) and `MATOS_NOTIFY_TOKEN`. The binding is the mark `InstalledApp.NotifySince`, set and cleared by the broker; the token is `mon_<app id>_<HMAC>` of the
  app and that time under a key MatOS makes once (`ProtectedSecrets["notify"]`), so nothing of it is stored, a new binding is a new token, and the token of an app
  that no longer consumes `notify` or is removed stops working. The app posts JSON `{title, text, severity, link, key, audience, to}` to the URL with
  `Authorization: Bearer <token>` (`202` with the people it reached; `400` with the problem; `401` for any bad token; `429` above 30 a minute per app) and
  `{key}` to `/api/notify/resolve` when it is over. The kind of an app's notification is `app`; its source is the app.
- **MCP**: `list_notifications` (read-only, every person, their own).
- Not built: notifications of the people's own apps beyond `notify` (an app has to consume it), a digest mail, per-app rules, push without https, a *Do not
  disturb* switch in the panel (the quiet hours of *Account, Notifications* hold mail and push).
  **MatAi** sends the reports of its automations through MatSMTP itself (Real-TTX/MatOS#4); later it can hand them to `notify` instead and the person's rules
  decide (a follow-up in MatAi, not built here).

### The fallback relay in MatOS Services (designed, not built)

A person without a mail account of their own has nothing MatSMTP can deliver through. **Designed only; not built and not deployed** (the owner decides; MatOS
Services is never deployed without the owner's go, docs/SERVICES.md "The notification relay"). The idea: MatSMTP gets an upstream *MatOS Services* besides its SMTP
accounts, and the service delivers only what cannot be abused as an open relay:

- only **notifications to the instance's own verified address(es)** (an address is verified once by a link the service mails to it; the recipients of every mail
  must be among them), never to anyone else;
- only for **instances linked to a Mattiverse account** (or registered for the free address), signed in with their key, so a blocked or returned name stops it;
- a **strict daily limit** per instance (a few dozen), and a size limit; above it the mail waits in MatSMTP's queue for the next day;
- the service passes the mail on through its **System mail** (docs/SERVICES.md "The System mail": the owner's own mail server, set in the admin area of MatOS
  Services; decided 2026-11-29: no paid provider, no port 25 from server1); the sender is the System mail's address (the instance's name as the display name, its own
  address as `Reply-To`), with SPF, DKIM and DMARC of that domain set at the owner's mail server, so the mail is not spam by design.

## Database conventions

SQLite (`matos.db`) holds the logic, JSON (`config/system.json`) the configuration.

- Tables are PascalCase and singular (`User`, `UserSession`, `InstalledApp`, `Job`, `Backup`, `BackupSchedule`, `ShareLink`, `AccessToken`).
- The primary key is always `Id` (64 bit). A table with a security key has a `Token` (UUID): `UserSession`, `ShareLink`, `AccessToken` (its secret only as a hash).
- Every row has `CreateDate`, `CreateUserId`, `UpdateDate`, `UpdateUserId` and `UpdateState` (0 deleted, 1 created, 2 updated).
  `Remove` becomes a soft delete and a global query filter hides deleted rows; unique indexes ignore deleted rows.
- Schema changes are EF Core migrations (`src/MatOS.Core/Data/Migrations`), applied at start.
- `Backup` and `BackupSchedule` only hold the backups and schedules of MatOS's own runner; those of MatDock live in MatDock.

## UI conventions

MatOS uses **MatUi**, the UI toolkit of [MatDesign](https://github.com/Real-TTX/MatDesign), so that it looks and behaves like the other Mat apps; the rules are MatDesign's rulebook.

- **The toolkit is a copy** in `src/MatOS.Web/wwwroot/matui` (CSS, one script, the icon sprite): the app works offline and as a PWA, and nothing is loaded from another site.
  `scripts/update-matui.ps1` brings a newer release from MatDesign. The app adds only what is its own: `mv-*` classes (app icons, the launcher of the home screen, the app frame, the wizard) in `matos.css`
  and a small script (clock, the search of the home screen, job log, wizard).
- **Shell:** the layout draws the menu (one menu for a user; Administration is a second menu behind the switcher for an administrator; Settings is a submenu), the user menu, the 3-state theme button,
  the version and the breadcrumb. Sign-in, setup, shared links and errors have no menu (`_Bare`). The theme is kept on the account (`/api/theme`) and in the browser.
- **Controls:** the tag helpers `<icon>` (a use of the sprite), `<app-icon>`, `<mat-field>` and `<tab-bar>` and the partials `_Toolbar`, `_Pager`, `_ValidationSummary` and `_StatusPill` are the one code base for them.
- **Lists:** the page model builds a `ListView` (the rows of the page, a `ToolbarModel`, a `PagerModel`) from the query string. The toolbar has a search field, Filter and Sort open dialogs. Every list has its toolbar
  on top, the pager directly under the table and its actions below, left-aligned.
- **Forms:** CRUD pages are a list and a separate page for create/edit. Buttons stand in one line from positive to negative: *Save, Back, (space) Delete*. The page validates (`novalidate`: no bubbles of the browser);
  a summary at the top links to the fields. After a save the page redirects and shows a toast. Dependent fields are shown only when needed (`data-show-if`).
- **The logo** stays the planet with its orbit, not the flat glyph tile that MatDesign's rule IDENT-03 describes: the owner prefers it.
- Mobile first where it counts: a drawer for the menu, tables become cards, dialogs are full screen, safe-area insets for notches.

### The page of an app

`Apps/Details` (reworked 2026-12-02: the owner found it neither pretty nor easy to take in) is one head and tabs, and it looks the same in a window of the home screen,
where the tabs are a segmented control.

- **The head** (`mv-apphero`, a card with a soft tint of the accent) on every tab: the icon, the name and its state, the tagline, a line of facts (the version: what the
  app says through the platform contract, else the tag of its image unless it is `latest`, `AppVersionOf`, `ImageReference.VersionTag`; the address; the node it runs on when there
  are nodes; the app source), and the everyday buttons: *Open*, *Stop*/*Start*, *Restart*, *Update* only while one waits (a dot). Everything else is in the menu
  behind the button with the three dots (`#app-more`, the toolkit's `data-menu-toggle`): *Back up now*, *Update*, *Share a link*, *Data folders*, *Move to another
  node*, and *Uninstall* last, apart, in red; while a job runs only *Share a link* is there. A failed install offers *Try again* and *Remove* in the head itself.
- **The tabs**: *Overview* and *Logs* for everyone; for an administrator also *Manage* (an app of the platform contract, `Apps/Manage`; the menu of its icon has *Manage* only then too, and for any other app the address leads to the details), *Updates* (its version,
  the image, the source, what the last look found, *Update*, *Check now*, the choice for the night; Settings, Updates links its apps there), *Backups*, *Storage*
  (owner, 2026-12-04: where it keeps its data, each data folder and further folder with its volume, where that is, its size and the free space of its disk from MatDock
  (apiVersion 13, `GET /volumes/{name}/space`), *Change where* on *Data folders*; `VolumeService.StorageOfAsync`; on another node all of it is asked there and each
  volume links to its page on that node, *Open Files* to the app's group there), *Network* (owner, 2026-12-04: its networks, whom it
  reaches directly, the choice and *Save*; "Networks" above), *Sharing* and *Compose* (the stack's files, the query `tab=files` as before).
  The Overview of an app whose entry has choices for the home screen has the card *On the home screen* (docs/CATALOG.md "Choices for the home screen").
- **The Overview**: a strip of figures (`mv-stats`: containers running, CPU and memory of its containers from the Task Manager's reading through MatDock when it
  measured them, the last backup and the updates, both links to their tab), the catalog's notes, then cards in two columns (one in a narrow window or on a phone):
  *Addresses* (the address, whether it opens in the window, the address for other apps), *Signing in the first time*, *Connections* (its bindings as a consumer in
  plain words with the app that provides each, and what its entry consumes that nothing provides yet: `CapabilityNames`, no app is named in code), *About this app*
  (installed, last update, the source, the website, the compose project and where the engines keep it) and *Containers* across both columns.
- The tab *Logs* is a card of its own (`data-app-logs`), so a richer log viewer can take its place.

### The home screen: MatOS

The home screen is a **small operating system** (the owner's choice of 2026-11-08/09, modelled on iOS, umbrelOS and the older matOS desktop), not a page of the toolkit:

- **Its own look.** `Pages/Shared/_Launcher.cshtml` with `css/os.css` and `js/os.js`: a status bar (the logo with the menu of MatOS, running tasks, the bell, theme, the person, date and time), the wallpaper over
  the whole screen, widgets of glass, app icons, a search and a dock of glass. Glass, colour gradients on the icons of the system and the system font are allowed there on
  purpose; the colours are the `--os-*` properties of `os.css`. This is a deliberate exception to MatDesign (SHELL-01, SHELL-03, COLOR-06) for the home screen,
  approved by the owner like the logo: do not bring the menu of the toolkit back to it.
- **Windows, like a desktop** (the owner's choice of 2026-11-11; before that there was one window at a time). Anything with `data-window` opens that page in a window
  of its own over the home screen: an iframe (`js/os.js` makes it from the template in `_Launcher`). In there a page of MatOS keeps MatUi for its content and drops
  the menu, the header and the breadcrumb (`js/window-mode.js` sets `mv-in-window` on `<html>` before the page is drawn; `mv-window-only` shows what only makes sense
  there, such as the tabs of the settings). A window has a title (the page's), Back (inside the window), Reload, Open in a new tab, and three lights: red closes it,
  yellow puts it away and keeps the app as it is, green fills the screen.
  - **A page looks like a part of its window** (`css/matos.css`, under `.mv-in-window`): rounder and tighter through the tokens of the toolkit, the title of the layout is
    left to the bar of the window (it stays for a screen reader), tabs are a segmented control, and the tabs of the settings and of the account (`mv-winnav`) are the
    sidebar of a window at least 720 px wide, like the settings of a desktop.
  - **Several at once.** The bar moves a window, its edges and corners size it, a click anywhere in it (also inside its page) brings it to the front; a double click on
    the bar fills the screen. Let go at the top of the screen it fills it, at the left or right edge it takes that half (the place is shown while dragging); dragged
    away it has its own size again. A new window opens a step beside the last one. A window that fills the screen ends above the dock.
  - **The dock is the taskbar** and stays above the windows: a dot under an app that has a window (a longer one for the window in front), and an icon for every
    window whose app is not in the dock, for as long as it is open. A click brings the window to the front; a click on the one in front puts it away. The menu of
    MatOS (the logo) shows the desktop (every window is put away) and closes all windows, and the status bar names the window in front.
  - **The taskbar** (the owner's wish of 2026-11-30: "when the current window is full screen, the taskbar should change into a Windows 11 taskbar, so that the window
    really is full screen; it may be a little narrower than the dock with its margin now"): while a window fills the screen (any that is not put away, not only the one in front) (the green light, a double
    click on its bar, let go at the top of the screen, *Fill the screen* in its menu), the floating dock turns into a flat bar along the bottom edge: its glass the
    whole width, square, no gap to the edge, lower than the dock with its margin (`--os-taskbar-h`), the icons smaller and in the middle, a short bar under an app with
    a window and a longer one in the accent under the window in front. The window then reaches down to it (`area()` takes the height of the bar). Restored, put
    away, closed, or another window or the desktop in front, it floats again. `updateTaskbar()` in `js/os.js` sets `body.os-taskbar` (in `sync()`, `setMode()`, at the
    start and end of moving a window, on a new size); `css/os.css` draws both forms with transitions (none with `prefers-reduced-motion`): the glass of the dock is its
    `::before`, which grows to the edges while the icons stay where they are. Windows 11 is the model for the shape and the place only: the look stays the shell's
    own (glass, `--os-*`). The button of *All apps*, dragging into and out of the dock and its menus work the same in both forms; a drag out of *All apps* puts the
    windows away first, so the app lands on the desktop. Not on a phone, where every window fills the screen over the dock and has its own bar to go home.
  - **What is kept.** Every app remembers the place and size of its window in this browser (`localStorage`), and the windows of a tab come back after a reload
    (`sessionStorage`: page, place, order, put away or not). The address keeps the page of the window in front (`/#/Store`), so a link with it opens that window; the
    browser's Back shows the desktop. An address in the hash is a path of this MatOS only.
  - **The home screen refreshes itself in place** (`refresh()` in `js/os.js`: the things are fetched and exchanged; the rate is `data-autorefresh` while something
    runs, and a page that loads in a window asks for it once): a reload would take the windows with it.
  - **The menu of an open app** (the owner, 2026-12-01: "a right click on an open app's icon should close the app, or a menu: to the front, full screen, close"):
    a right click (a long press on a touch screen, the key for the menu or Shift+F10 on a focused icon) on the icon of an app that has a window open, in the dock
    (the floating one and the taskbar), on the home screen and in *All apps*, starts its menu with the window's actions, like the dock of a Mac: Bring to the
    front (Show when it is put away), Minimize, Fill the screen or Restore (not on a phone), Reload, Open in a new tab, Close window (Close all N windows when the
    app has several); then a line and what the icon has besides (New window, Keep in Dock or Remove from Dock, Add to home screen, its quick actions, Details).
    `windowsOfIcon()` finds them by the app of the icon (`data-window`), `windowEntries()` draws them (in the drawer the drawer goes first). An icon without a
    window keeps Open. The arrows walk the menu, Escape closes it. The bar of a window and its icon in the taskbar keep the window's own menu (Back, the place on
    the screen); before this it was shadowed by the phone's menu button of the same name and never opened.
  - **A window that loads** (the owner, 2026-12-01: "when the frames load one does not see that it does something, also when an app opens"; `js/os.js` "a window
    that loads", the parts in the template of `_Launcher`): opening shows at once the icon of the app in a ring that turns over the empty window (it fades in
    after a moment, so a page that comes at once does not flash), and a thin bar under the bar of the window; a page that loads in a window that shows one
    already (a link or a form in it, Back, Reload, a page of a menu) shows only the bar, the page before stays seen. A page of MatOS says when it leaves
    (`js/window-mode.js`, `beforeunload`, the message `mv-loading`; not for a download), an app of another address cannot: its window loads `Apps/Open`, whose
    load waits for the app in it, the sign-in through MatIdentity included, and Apps/Open reports the Reload of its app and the moment it has loaded. An app with a MatUi that
    knows `mat-app-loading` (MatDesign docs/PLATFORM.md "A page that loads") says itself that it leaves for its next page; `js/window-mode.js` takes it from the app's frame and origin only and
    passes it on with `soft` (the bar ends by itself after ten seconds: the answer may have been a download). An app without it shows no bar for its own links: no browser tells the page around
    it. An address this device cannot reach leaves a white frame: Apps/Open asks for it (a request without CORS fails only when nothing answers) and says so instead. After ten
    seconds it says the page is still loading and offers Reload and Open in a new tab; a page that could not be loaded (the browser's own page of an error, which
    this MatOS cannot read) says so with the same two buttons, Reload asks for its address again. An app that forbids a frame has its own page in Apps/Open
    (FrameProbe), as before. A click on an icon (the home screen, the dock, the drawer, a quick action) gives it a short bounce at once, like the dock of a Mac.
    No motion: the ring and the bar stand still, the icon only dims a moment.
  - **On a phone** a window fills the screen, with a bar at the bottom to go home; the windows are switched with the dock. There is no status bar there: the app
    MatOS has what it holds (below, "Installed as an app").
- **Cells: things stay where the person puts them** (free positioning, the owner's wish of 2026-11-30: "freie Positionierung von Apps!"). A page is a grid of
  cells (8 columns on a large screen, 6 in between, 4 on a phone; as many rows as the person likes, the screen shows the rows that fit and the rest continues on
  the next screen, `data-continues`). An app or a folder takes one cell, a widget two by one, two by two or four by two; nothing reaches over the edge of a
  screen. The rules are `js/home-grid.js` (pure, `window.MatOSGrid`, tested with `node --test tests/js/home-grid.test.js`, also in CI): `place()` gives every
  thing its cell, `drop()` lets one go at a cell.
  - **Kept per number of columns** (`HomeLayout.Cells`, `"cells": {"8": {"a:matdo": [2, 0]}, "4": {...}}`, the row counted over all the screens of the page;
    checked on the server: a known number of columns, inside them, below `HomeLayout.MaxRows`). A phone and a large screen each keep their own arrangement; the
    pages (which thing is on which page), the dock, the folders and the sizes stay shared. Chosen so that another size of the screen never breaks an
    arrangement: a page that has no cells at this number of columns flows as it always did, in the reading order of the arrangement of the nearest other
    number of columns (so a phone keeps the order chosen on a large screen), and a kept cell that no longer fits (a shorter screen, a grown widget) moves to the
    nearest free cell without being stored there.
  - **Nobody's home screen jumps** (the migration): a layout of before has no cells, and a page without cells flows exactly as before (`place()` without cells
    is the old flow: one after the other, an earlier thing never moves for a later one, a widget after icons on the next row when its start is free, else on
    the next pair of columns; the home screen as it comes fills what is left of a screen first). Cells are written only when the person moves something: from
    then on every thing of that page keeps its cell (`pin()`), so a gap stays a gap.
  - **Dragging** (`moveDrag()`, `dropAt()`): the thing takes the cell its top left is nearest to; what it covers moves aside to the nearest free cell (on the same
    screen while it has room, the fewest steps, then the first in reading order: predictable, never a swap of different sizes). A free cell is taken at once,
    one with something on it after the pointer rests there a quarter of a second (or when it is let go there), so a thing on the way does not flee before the
    pointer reaches its middle: held over the middle of another app it still makes a folder (the folder takes the cell of that app). The page under the pointer
    is found by where the pages are, not by what is drawn there (a thing gliding to another screen). Escape puts every cell back. **The arrow keys** move the thing that has the focus one cell while editing (`nudge()`); *One place
    back/on* in its menu takes the cell of the thing before or after it in reading order.
  - **What is new takes the first free cell**: an app installed later, *Add to home screen* of the drawer, a widget of the gallery, *Show again*, an app out of a
    folder; *To page N* too. Taken off the screen, a thing leaves a gap.
- **Installed as an app** (the manifest `wwwroot/manifest.webmanifest`, `display: standalone`; the owner's report of 2026-11-30: "opened as a PWA the bar at the clock is
  wrong until I open and close an app, and the theme does not refresh properly"):
  - **The status bar keeps clear of the top of the device** (a notch, an app drawn edge to edge under the device's own bar): `--os-safe-top` is
    `env(safe-area-inset-top)`, and `--os-status-h` (34 px) *includes* it. Before, the inset was padding inside a bar of a fixed height
    (`box-sizing: border-box`), so the logo stayed at the top while the bell and the clock were pushed below the bar into the page and the windows. Everything
    that keeps clear of the bar (the windows, the menus, the drawer, the gallery, the panel MatOS) uses `--os-status-h`, and `area()` measures the bar. The
    insets left and right are kept too.
  - **A phone has no status bar** (the owner, 2026-11-30: "as a PWA I have two clocks on top of each other; take the bar with the clock away on mobile, my iPhone
    has one already; a MatOS app that cannot be removed, where I find everything of that bar"). At the width of a phone (700 px, the same rule as the rest of the
    home screen, also in a standalone app) `.os-status` is not drawn and `--os-status-h` is the inset alone: nothing hides under the notch, a window starts right
    below it, and the strip above a window has the colour of its bar. Instead **the app MatOS** (the planet, `Launcher.MatOSKey`, `s:matos`) is first in the dock as it comes.
    It cannot leave the home screen (`data-os-fixed`, `fixed()` in `js/os.js`): no minus while editing, no *Remove* in its menus, dragged out of the dock it glides
    back, it never goes into a folder, and the server puts it first into a dock that lacks it unless it is on a page (`HomeLayout.Keeping`, `Launcher.KeepMatOS`;
    taken off the screen by an older version, it waits with what was never placed). It may be moved and put on a page; the drawer lists it. A larger screen does
    not show it: its status bar has all of it. It opens **the panel MatOS** (`#os-center` in `_Launcher`, "the panel MatOS" in `js/os.js`), a sheet of glass like
    the drawer: the person (to the account), the notifications (the unread number, also on the planet, kept by `bell()`), what runs, the theme (System, Light,
    Dark, saved like the button), then the entries of the menu of MatOS, its settings and the account, copied from those menus each time it opens (one place
    where they are written; *About*, *Show the desktop*, *Edit the home screen*, *Sign out* work as there). An entry that opens something closes it; Escape, its
    button, a click beside it and Back close it, the focus stays in it. The menus of the window in front stay behind the menu button of its bar, as before.
  - **The strip under the device's bar** (iOS draws its clock over an installed app: the owner, 2026-12-03, "no background, sometimes blurred at the top"):
    `.os::after` is a solid strip of the height of the inset, always `--os-chrome`, above everything of the home screen (the folder, the drawer, the panels and the
    gallery blur the screen under them, never that strip). Without an inset it has no height. The e2e reads its pixels with a simulated inset.
  - **Fitted again** (`refit()` in `js/os.js`): an installed app does not always know its insets and its height when it paints first (started from the home screen
    of a phone, brought back), and a browser may keep what it measured then until the style of the page changes (that was why opening and closing a window put it
    right). On `pageshow`, a turn, coming back into view, a new size of the visual viewport, a change of `display-mode` and once the fonts are there, the class
    `os-refit` asks for the styles anew, the windows take their places again and the bar of the browser its colour.
  - **The bar of the browser is the colour of the status bar** (the owner's PWA rule: the status bar and the background of the app read as one): `--os-chrome` in
    `os.css` (light, dark; while a window fills the screen, on a phone always, on a larger screen a window of the whole screen, the colour of the window's bar
    (`--os-bar-solid`), and the status bar is then solid in it: no glass over the wallpaper, the bars read as one; the owner, 2026-12-03: "looks silly with a
    maximised window"), written first by `_Head` (`Ui.Chrome`: one `<meta name="theme-color">` per
    scheme while the theme is System) and kept current by `paintChrome()` (the theme, the scheme of the device, a window in front); the manifest's `theme_color` is
    the light one, so no accent flashes at the start. A unit test holds `Ui.Chrome`, `os.css` and the manifest together. The home screen has the look `airy` like
    every layout, and under a look `matui.js` writes the colour of the header bar into every theme-color meta; `_Launcher` therefore carries `data-theme-color="own"`
    (MatUi 0.14.0, MatDesign COLOR-12), so the metas stay `paintChrome()`'s (`WebUiTests` holds both attributes). The pages outside the home screen write the accent
    for the first paint, and `matui.js` replaces it with the colour of their header bar (the look).
  - **The theme changes in place, everywhere in this browser**: the theme in the menu of the person (System, Light, Dark under the head of the avatar's menu, the owner's
    choice of 2026-12-03: not a button of the status bar; on a phone the panel MatOS has the same control) (and a theme chosen in a window or in another tab: `js/matos.js` takes the
    `storage` event of `mat-theme` and applies it with `MatUi.theme`) changes `data-theme`; the colours of the shell, the dark wallpaper of Orbit and the widgets
    follow through CSS, the windows of MatOS through `syncTheme()`, the bar of the browser through `paintChrome()`; with the theme System, a device turning dark
    changes all of it through `prefers-color-scheme`. The windows of installed apps (another address) keep their own theme: the platform has no message for it yet.
- **Pages that belong to the whole tab** (sign-in, a shared link: `_Bare`, `<html data-top-level>`) leave the window; an error of a signed-in person
  (404, 403, 500: `data-window-error`) stays in it and its *Back to Home* closes the window (with the tab taken, the home screen restored the window and with it the error, without an end); a link to `/` inside it puts the window away, and a page that
  lands on the home screen closes it. Opened directly (a new tab), every page still has the shell of the toolkit with its menu.
- **Everything is an app.** The parts of MatOS (`Support/Launcher.cs`): Activity and Users on the screen, Store, Apps, Backups and Settings in the dock as it comes (a user gets
  Apps and the account); each of them, and each engine, is in *All apps* and can be put on the screen or into the dock. An installed app opens in a new tab by default (its own address); its menu (a right click, a long press) opens it in the window instead
  (`/Apps/Open`, which falls back to a button when the app forbids a frame) and can make that its default in this browser (localStorage).
- **The engines are part of the system**, not apps between the others: a widget with the six and their state (from Docker), and the folder *System* with them as apps.
  The icon of an engine opens the engine itself, like every app (the owner's wish of 2026-12-24; `EngineRow.Window`: `/Apps/Open?id=`, before it is installed the page about it). The page of
  MatOS about it is behind the info button in the bar of its window, *About ...* in the menu of its icon and of its window (`data-about`, `data-win-about`; `data-window-about` of `Apps/Open`: an
  engine's `/Engines?id=`, any other app's `/Apps/Details?id=`). MatAi, the one engine a person opens to use it, has its icon with the apps once it is installed; the others start off the screen.
  The page about an engine (`/Engines?id=`, `Support/EngineOverview.cs`): its state and version (its API), what it keeps for MatOS and which of
  your apps it serves (a stack, a route, a DNS record, the sign-in, a relay user), and its own pages: **here in the window** when the engine lets MatOS frame it,
  else in a new tab. An engine allows the addresses in `MAT_FRAME_ANCESTORS` (MatDesign docs/PLATFORM.md, "Shown inside another app"), which MatOS fills before
  it deploys an app whose compose file names it (`Core/Integrations/FrameLink.cs`: the route behind the proxy, `localhost`, `127.0.0.1` and the configured address with the port
  MatOS is published on, the addresses people signed in from). `Support/FrameProbe.cs` asks the app first (`FramePolicy`: `frame-ancestors` wins over
  `X-Frame-Options`, judged for the address of the page) and offers a new tab otherwise. Older engine images refuse frames: they show it after an update.
- **Every app in the window** (the owner's question of 2026-11-27: every app runs through Matcad, so Matcad can set the frame header). An app whose compose file does
  **not** name `MAT_FRAME_ANCESTORS` (MatMail, Matmon, a third-party app, ...; `FrameHeaders.TakesOrigins`) gets response headers on its Matcad route, host route or
  port route alike (`Core/Integrations/RouteFrameHeaders.cs`, decision in `FrameHeaders.cs`): `X-Frame-Options` removed and
  `Content-Security-Policy: frame-ancestors 'self' <the origins of FrameLink>`, so MatOS (and the app itself) may frame it and no other site. **Only when the app
  sends no content security policy of its own**, asked at its address inside Docker (the sign-in page a redirect leads to counts). The decision: Matcad sets a
  header of the route as a whole (Caddy's deferred `set`) and cannot add a directive to the app's policy, so writing ours would drop the app's other directives
  (scripts, styles, ...), and removing only `X-Frame-Options` would let every site frame it. An app with its own policy therefore keeps both untouched and opens
  in a new tab when that policy refuses the frame; its page (*About this app*, "Window") says so with the reason. (Accepted: an app that sends a policy only on
  some pages, not on its start or sign-in page, loses it on those pages.) Written with every binding of `web.route` the broker makes or renews (install, update,
  redeploy, *Connect the engines*), only on a Matcad with the capability `responseHeaders` (0.13.0), only on routes marked `managedBy: matos`; headers an
  administrator set on the route stay, and a frame header of their own (an `X-Frame-Options` with a value, a policy that is more than `frame-ancestors`) wins:
  MatOS leaves the route alone. They come off when the app takes `MAT_FRAME_ANCESTORS` or sends a policy, or when Matcad's own *Allow embedding* is on, and go
  with the route when the app is removed. While the app does not answer (three tries) the route keeps what it has until the next connect. `FrameProbe` judges
  the answer the browser gets: the app's own headers with those of the route applied (`FrameHeaders.Through`, also *Allow embedding*), because the route's
  public address cannot be reached from inside Docker.
- **Widgets** are cards in the grid of the apps (two cells, or two by two): today (the time, the greeting: the page's h1), the engines, apps running, the last backup
  (amber after seven days or with none), the activity, Docker. The search above the dock is the way into *All apps*: what is typed there opens the drawer searching for it (key `/`).
- **The wallpaper** is a picture of the account (`User.Wallpaper`, the claim `matos:wallpaper`, `Core/Users/Wallpapers.cs`, the tab *Home screen* of the account).
  The default is *Orbit*, the planet of the logo, light or dark with the theme; *Silk* follows the theme too; Earth, Jungle and Lagoon are views from above; Dawn, Coast, Dunes, Mountains, City, Forest and Aurora are scenes at eye level,
  Nebula and Marble the sky and an abstract one (the motifs of the first MatOS, drawn again); *None* is the plain background.
  More scenes in `scripts/wallpapers/more.js`: Neon, Alley and Synthwave (city and cyberpunk; the signs carry made-up glyphs, never words), Roadster, Trails and Wedge
  (its id is still `retro`; cars of our own shape, no make), Glass, Mesh, Chrome, Low poly and Blocks (abstract), Lake, Blossom and Ocean (nature), Planet (space). *Teal* is one colour of the stylesheet, without a picture (`Wallpapers.IsPicture`).
  The picker groups them (`Wallpaper.Group`, in the order of `Wallpapers.Groups`: MatOS, Nature, City and cyberpunk, Cars, Abstract, Space), four in a row, two on a phone.
  The pictures are drawn, not downloaded: `scripts/wallpapers` (`node scripts/wallpapers/render.js [names]`, Playwright's headless shell). Orbit, Silk, Earth, Nebula, Mountains, Dunes, Forest, Ocean, Aurora,
  City, Neon and Marble are computed per pixel by a shader (`shaders/<name>.frag`, `shade.js`: WebGL2 on the graphics card, in tiles, several samples per pixel, dithered; the owner, 2026-12-24: the flat
  ones "look cheap"), the others are SVG with noise filters (`views.js`, `scenes.js`, `more.js`); a shader wins over an SVG of the same name.
- **The looks** (`Core/Users/Looks.cs`, the tab *Home screen* of the account, above the wallpapers): how MatOS is drawn for a person, apart from light and dark, which every look has.
  The account keeps it (`User.Look`, the claim `matos:look`; `SessionValidation` brings another device up to date), every layout writes it as `data-os-look` on `<html>`
  (`Ui.LookAttribute`; nothing for the look of MatOS, and `data-look` beside it is the toolkit's), but the first start's, which always has the look of MatOS. Saved in a window, the home screen and all open windows change in place
  (`js/window-mode.js` sends `mv-look`, `setLook()` in `js/os.js`). A look other than MatOS's own has its own wallpaper (`User.LookWallpaper`, empty = the one it comes with,
  `Looks.WallpaperOf`), so the picture chosen before is there again on the way back.
  - **Retro** (the owner, 2026-12-24: "like Windows 98"; no name, logo or picture of Windows): `css/retro.css` (the palette `--retro-*`, light and dark, the only place with colours; the
    tokens of MatUi and the pages) and `css/os-retro.css` (the home screen, names the palette only). `_Head` links both last and always; everything in them applies under the attribute
    (`LookTests`). On a larger screen the status bar and the dock are one taskbar along the bottom edge: `barBelow()` in `js/os.js` says so, and `area()`, the halves, the sheets and the menus count
    with it. Every window has a button with its name there, the apps kept in the dock are the small icons before them, the menu of MatOS is the Start button's with
    *Programs* (every app, filled when it opens), and the menus a page declares are in its window under the title bar (`placeBar()`), not in the status bar. A phone keeps the shape of every look.
    The icons of the parts of MatOS are pixel pictures of 32 by 32 (`scripts/retro-icons/draw.js`, no package needed); apps and engines keep their icon, and the pages of installed apps
    their own look.
  - **Modern** (the owner, 2026-12-25: "windows 11 style theme"; no name, logo or picture of Windows): `css/modern.css` (the palette `--modern-*` and the pages) and `css/os-modern.css` (the home
    screen), built like Retro. The taskbar has its icons in the middle and the tray at the right; an app has one icon there as in the dock, with a line while it has a window. The button of *All apps*
    is the Start button and the drawer its menu: a panel over it with the search, every app, and at the foot (`.os-drawer__foot`) the person and the menu of MatOS, which a right click on the Start
    button opens too. The icons of the parts of MatOS are SVGs (`img/modern`), its wallpaper is *Silk* (`shaders/silk-*.frag`, light or dark with the theme).
  - What a look changes in the shape is in `SHAPES` of `js/os.js`: `below` (the taskbar at the bottom), `buttons` (a button for every window, *Programs* in the menu: Retro), `start` (the drawer is the
    Start menu: Modern).
  - Another look needs an entry in `Looks.All` and in `SHAPES`, its colours in `Ui.Chrome.Of`, its stylesheets under its attribute (`_Head`) and its picture `img/looks/<id>.jpg` (`LookTests`).
- **What the apps add** (contract 2, `contributes` of their `/api`; `Support/HomeContributions.cs`, `Core/Integrations/ShellRules.cs`): an app with launchers gets
  one icon per launcher instead of its own (its picture from the app, served by MatOS at `/apps/icon/{id}/{launcher}` and cut to its tile: the margin of the app's own tile was a black frame in the
  dark theme, `LauncherIcon`; `/Apps/Open?id=&path=` in the window, its address in a tab; a badge from a key of its state), its quick
  actions are entries of the menu of the icon (`data-quick`), and its widgets stand after the ones of the system (`stat`, `meter`, `tiles` from `/api/state`, `list` from
  `/api/widgets/{id}`; `_AppWidgetBody`). Who sees what follows `audience` (`admin` for administrators); widgets with the values of the `person` who is looking are left out
  until MatOS can ask an app on a person's behalf. The definitions and values are asked with a short timeout and kept a little while (`AppManifests`, `ManifestCache`),
  so a slow or stopped app does not hold the home screen up; a widget with `refresh` makes the home screen reload itself that often (at least every 30 s).
  - **A launcher's window is the launcher's**: it has the launcher's name and picture, not the app's (Matgate's *Terminal* opens a window called *Terminal* with the
    Terminal picture). The icon on the screen and in the dock names it (`data-window-name`); `js/os.js` keeps that name in the title bar, the dock, the loading screen and the
    status bar whatever page of the app the window shows (the page `/Apps/Open` is titled with the app's name), and after a reload of the home screen (`name` among the
    windows kept in `sessionStorage`); the picture is the launcher's icon (its `data-window` is the window's key). The address of such a window (`#/Apps/Open?id=&path=%2F…`)
    is compared decoded, so a reload finds the window it restored instead of opening a second one under the app's name. A plain app icon and every other window take the
    title of their page, as before.
  - **A stopped app keeps its widgets and launchers in their places** (the owner's wish of 2026-11-29). An app Docker says does not run is not asked at all, and one that does
    not answer in time is treated alike: its launchers and widgets come from the last definition it gave while this MatOS runs (`AppManifests.LastKnown`, kept 30 days),
    asleep (`AppWidgetView.Asleep`, `data-asleep`): the same place and size, its head, and one calm line ("Stopped", "Not answering"; "Back when MatDo runs"); it opens the
    app's page, where it is started. The home screen then looks again every minute, so the values come back by themselves. When the app said nothing since MatOS started,
    a widget the person placed keeps its place too (`IndexModel.AsleepWidget`: its id in words, the size the person chose), so a save meanwhile never drops it.
- **The person arranges it, the account keeps it** (`js/os.js`, `Core/Users/HomeLayout.cs`, `User.HomeLayout` as JSON, `PUT` / `DELETE /api/home` with the anti-forgery token
  in the header `RequestVerificationToken`). Every thing of the home screen has a key (`w:today`, `w:<slug>/<widget>`, `a:<slug>`, `a:<slug>/<launcher>`, `s:jobs`, `f:system`, a folder of the person's `f:<id>`;
  `IndexModel.ArrangeAsync`); the layout is the pages with their keys in order, the keys taken off the screen, the size chosen for a widget, the dock and the folders. The page draws it as the
  person left it: what is new (an app installed since) joins the end of the first page (unless it starts off the screen: the parts of MatOS of the dock and the engines, see *All apps*), what is gone drops out, an empty page goes, and a layout that cannot be read is the
  home screen as it comes. What is off the screen is drawn out of sight (`.os-hidden`), so that it comes back without a reload.
  - **A right click everywhere** (a long press on a touch screen; Shift with the right click is the browser's own menu, a field keeps the browser's menu): an app (open, its quick
    actions, details), a widget (open it or the row under the pointer, its size: small, medium, wide as far as it offers them), every thing of a page (one place back or on,
    to another page or a new one, off the screen, edit the home screen), the dock, the bar of a window and its icon in the dock (back, reload, a tab, fill the screen, a half, put away, close, close all) and the empty screen
    (edit, add a page, add a widget, All apps, show again what is off it, the wallpaper, the store and the settings for an administrator, reload, reset).
  - **Dragging**: the mouse drags a thing at once (a copy follows the pointer, the others glide out of the way); a finger drags while editing, else it swipes the pages.
    Like a phone, a long press opens the menu and a finger that then moves on without lifting closes it, begins editing and drags the thing (`held` in `js/os.js`; the
    page does not scroll under it). Nothing of the home screen is text to select (no selection, no callout of the browser, no grey flash under a finger): only fields are (`.os` in `os.css`).
    Waiting at the edge of the screen or over a dot turns the page and takes the thing along; past the last page a new one begins.
  - **The home screen never scrolls**: it is exactly the window (status bar, pages, dock). A page shows what fits on the screen; the first thing that reaches below it and all
    after it continue on a page of their own right after it (`data-continues`, `flow()` in `js/os.js`; the grid places things in order, so an earlier thing never moves for a
    later one, and a later icon never fills a hole between widgets). A widget that follows icons starts a row of its own at the left, or else on a pair of columns
    (`os-at-N`). The home screen as it comes (`data-os-default`, the person never arranged it) lets later things fill what is left of a full screen before the next page
    begins; the person's own order is never changed. The account keeps the person's pages, not the screens, so the same arrangement fits a phone and a large screen; a new size of the window lets them flow again.
  - **Pages** side by side, a sideways strip that snaps (`.os-pages`, `.os-page`): a swipe, the dots, the arrow keys. A reload (the home screen refreshes itself) comes back to
    the same page; it waits while the person edits or drags (`os-hold`).
  - **Editing** ("Edit the home screen"): the things wiggle, each has a minus that takes it off the screen (Delete does it by keyboard), a widget that offers more than one
    size has a size handle at its lower right (dragged, it takes the nearest size: two columns or four, one row or two, among those it offers; a click or Enter takes the
    next one; `sizeFor()` in `js/os.js`), the bar instead of the search has *Add a page*, *Add a widget*, *Show again* (apps and folders) and *Done*; a tap beside the
    things ends it.
  - **The widget gallery** (the owner's words of 2026-11-29: "the whole widget management isn't good yet"; like the widget gallery of a phone): *Add a widget* in the menu
    of the screen, in the bar while editing and in the menu of MatOS opens a sheet with every widget there is (`Core/Users/HomeGallery.cs`, `IndexModel.Gallery`): MatOS's
    first, then a group per app (its icon and name), each with a line on what it shows, a live preview (the widget itself, cloned from the page in the size chosen and
    drawn smaller), its sizes and *Add*. One on the home screen says *Added*; one that is not (never placed, or removed: a removed widget waits here, its minus or
    *Remove widget* in its menu put it back into the gallery, never away) is added by *Add* or a click on its preview at the end of the page that is seen, or dragged by its
    preview onto the page, where it is let go (Escape puts it back). *Show again* lists only apps and folders. Kept like everything else (`hidden`, `sizes`); nothing new in
    `HomeLayout`, so old layouts load as they are.
  - **A widget that cannot show its values says so**: an app that runs but whose values do not come (`PlatformClient.TryGetStateAsync`, `AppManifests.NoValues` and
    `NoRows`, `AppManifests.Answered`) shows the asleep state ("Not answering") instead of dashes, and a list that did not come is never "Nothing here yet".
  - **Stacks** (several widgets in one place, swiped) are not built: a place holds one key (`HomeLayout.Pages`), and a sideways swipe inside a widget would fight the
    swipe of the pages on a phone. The gallery and the sizes cover what the owner asked for; a stack would need a nested key in the layout and its own gesture.
  - **The dock the person keeps** (the owner's wish of 2026-11-29: "you can't customize the taskbar at all"; modelled on the dock of a Mac): an app is kept there by a drag
    from the screen (a gap opens where it will be; it stays on the screen too) or *Keep in Dock* in its menu (a tick; once more takes it out); the icons are dragged into
    another order; one dragged up and away from the dock, *Remove from Dock* in its menu, or its minus while editing takes it out; *Reset the Dock* (its menu, the menu of the
    dock) brings back the dock as it comes. What can be kept: every app and launcher of the screen and every part of MatOS (`IndexModel.DockItem`; the parts of the dock as it
    comes and of the screen). All of them are drawn: those kept in the dock (`data-os-dock`), the others out of sight (`data-os-dockable`), so that nothing needs a reload.
    The layout keeps `dock` (the keys in order; `null` is the dock as it comes, `[]` an empty one, `HomeLayout.DockOr`); an app that is gone drops out, a new one does
    not join a dock of the person. The taskbar follows: the first window of an app kept in the dock has its dot under it, every other window has an icon of its own
    after the separator (`reconcileEntries()` in `js/os.js` when the dock changes). A change of the dock alone keeps the pages as they come (`pages: []`).
  - **Folders of the person** (the owner's question of 2026-11-29: "you can't put apps into a folder either?"; like a phone): an app dropped on the middle of another
    app's icon makes a folder of the two at that place (the other one shows it takes it), which opens with its name to be given; an app dropped on a folder goes in.
    In the open folder the apps are moved like the things of a page, and an app dragged out of the panel closes it and is a thing of the page that is seen. The name is
    renamed by a click on it (or *Rename* in the menu of the tile; Enter keeps it, Escape not); *Delete the folder* puts its apps on the page where it was; an empty
    folder stays until it is deleted (it says so). The menus do all of it without dragging too: *Into <folder>*, *Into a new folder*, *Out of the folder*.
    Only an app goes into a folder (`a:` or `s:`, never a widget or a folder); the folder *System* stays the home screen's own (the engines). The layout keeps
    `folders`: `{key: "f:<id>", name, items}` (`HomeFolder`; 1 to 40 characters, no control character; at most 60); an app in a folder is on no page (`HomeLayout.Arrange`),
    an app that is gone drops out of its folder. The tile is a thing of a page (`f:<id>`, `HomeKind.UserFolder`: moved, taken off the screen, shown again like the
    others), the panel (`data-folder-key`, its id `os-folder-u-<id>`) holds the apps as things (`data-home-key`), so they keep their menu, the dock and editing (they
    wiggle and have a minus); `paintFolder()` draws the small icons of the first nine on the tile. *All apps* lists the apps of a folder as apps.
  - **All apps** (the owner's wish of 2026-11-30: "when I take things out of the dock, I want *All apps* like on Android, which comes in animated, where I see all the
    buttons and get them back onto the desktop or the dock"; like the app drawer of a phone): the drawer (`#os-drawer`, `openDrawer()` in `js/os.js`) has every app the
    person may use in one grid, A to Z, with a search on top, wherever the app is: on a page, in a folder, in the dock, off the screen, or never placed. Its entries are
    copies of the app things of the home screen (their `data-home-key`, icon, `data-window` and menu), painted when it opens, so it is always as the home screen is
    and needs no list of its own. It opens from the button in the dock (left of the apps kept there; the grid of dots of a phone, drawn in `os.css`), a swipe up on the
    home screen (touch), the search above the dock (what is typed goes on in the drawer's search), and *All apps* in the menu of MatOS and of the screen. It slides up as
    a sheet of glass over the veiled screen (on a phone it fills the whole screen, without a grip, clear of the phone's clock) (no motion with `prefers-reduced-motion`) and closes with Escape (a search with text is cleared first), a swipe down from
    the top of its grid or its head, a click beside the apps (the veil, the sheet around the grid, below the last row), Back (opening it is a step of the tab's
    history with the same address; closing it otherwise takes that step back), and when an app opens from it. The keys: down from the search into the grid, the
    arrows in it (one app holds the Tab), up from the first row back to the search, Enter in the search opens the first app; Tab stays in the drawer.
    A click opens an app in its window as everywhere. **Dragged out** (the mouse at once; a finger holds it first, which shows its menu, and then drags) the drawer goes
    and the app's own thing follows the pointer over the page that is seen, as any dragged thing: let go on the page it is there (out of the folder it was in), on
    the dock it is kept there and stays where it was, on another app it makes a folder, Escape puts it back. **Its menu** (a right click, a long press): *Add to home
    screen* (an app that is not on the screen: at the end of the page that is seen) or *Show on the home screen* (its page, or its folder opened), *Keep in Dock*
    (a tick), then the entries of every app (*Open*, *Open in a new tab*, its quick actions, *Details*). The parts of MatOS of the dock as it comes (Store, Apps,
    Backups, Settings; a user's Apps and Account) and the engines (`a:<slug>`, `HomeKind.EngineApp`; the folder *System* keeps them as well) are things of the home
    screen now that **start off the screen**: `HomeLayout.Arrange(keys, offScreen)` puts those it never saw into `ArrangedHome.Spare` instead of the first page
    (drawn out of sight in `data-os-spare`, never sent back in `hidden`); once the person places one (a page, a folder, or takes it off the screen) it is theirs like
    anything else, and an engine can be kept in the dock. Old layouts load as they are. *Show again* stays for what the person took off the screen.
- **The menu of MatOS** (the owner's wish of 2026-11-29: "click the MatOS icon top left, like on macOS, and see Settings etc."): the logo and the name in the status bar
  (`.os-status__brand`, the planet of `img/logo.svg`) open a menu of the shell's own look (`#os-brand-menu`, `data-os-menu` like the person's): its head with the version,
  *About MatOS* (a small dialog: the planet, the version, the name, where the updates stand, a way to them), *Settings* with its parts in a submenu beside it (General,
  Address, Engines, Nodes, Updates, System; People, Volumes, the setup assistant; opened by the pointer resting on it, a click or the right arrow, the left arrow or Escape
  goes back), *Updates* (a red badge, and a dot on the logo, while an update waits: `UpdateSettings.Notice`), the store, Activity (the number running), the Task
  Manager and the backups, then *Show the desktop* and *Close all windows* while there are windows, *All apps*, *Edit the home screen*, *Classic view* and *Sign out*. A user has the
  account and the apps instead of the settings. Every page opens in a window (`data-window`); the arrow keys, Home and End move in it, Escape closes it. On a phone (the owner's wish of 2026-11-29) the
  planet alone stands left of the clock and opens the same menu, as wide as the screen; the settings open just below their entry there (no room beside it).
- **The classic view** (the owner's question of 2026-12-02: how to see the menu on the left, and can the view be switched): MatOS has two views of the same pages,
  the home screen and the classic view, `_Layout` with the menu of the toolkit on the left (the view of every page opened directly at its address). The switch is
  visible in both and remembers nothing (the owner's choice: signing in and `/` stay the home screen). *Classic view* in the menu of MatOS (`data-os-classic`, also in
  the panel MatOS of a phone) opens the page of the window in front in this tab when it is a page of MatOS (`classicPath()` in `js/os.js`, set each time the menu
  opens), else its own home, `/Home` (no window, or an installed app's window of another origin): the home screen in a simpler form (the owner's wish of 2026-12-24; `Pages/Home`, a page model on
  top of `IndexModel`): four figures for an administrator, the apps in the person's order, their folders, the values of the apps' widgets, the parts of MatOS and the engines, as plain links with
  nothing to arrange. The classic view goes back by *Home screen* in its header bar (`data-view-home`, a
  `mat-topbar__actions` icon of SHELL-17) or in its menu (`Support/Navigation.cs`, below *Home*); both are `/`, where this tab's windows come back as
  they were (`sessionStorage`). In a window the header bar and the menu are hidden (`mv-in-window`), so neither opens the home screen inside a window.
  **An app is never framed in the classic view** (the owner's wish of 2027-01-01: two menus side by side): every link to `/Apps/Open` opens a new tab there, and
  `/Apps/Open` in a tab gives its place to the app's own address (`data-app-address` on `<html>`, `classicApps()` in `js/window-mode.js`). The page is for the windows of the home screen.
- **The menus of the window in front** (the owner's wish of 2026-11-30: "apps send a JSON in their HTML so that their commands go into the header bar, like on macOS";
  MatDesign docs/PLATFORM.md "The menus of the window in front", a proposal there): a page declares its menus in `<template data-app-menu>` with JSON (the tag helper
  `<app-menu model="...">`, `Controls/AppMenuTagHelper.cs`; a template is never run, so it is no inline script). An item is a link (a path of the app, opened in its window), a
  command the page handles (`data-app-command="<command>"` on a button is clicked; `data-app-command-when="changed"`: offered once its form changed), a submenu (one level) or
  a line; `disabled`, `checked`, `hidden`, `shortcut` (only shown). When a window's frame has loaded a page, `js/os.js` forgets its menus and says hello (`mat-shell-hello`)
  to the origin it opened there; the page answers (`mat-app-menu`: `js/window-mode.js` for MatOS's pages, `matui.js` for an app with the toolkit's part), and a chosen command
  goes back (`mat-app-command`). The home screen takes a menu **only from the frame of that window and the origin it opened** (`frameOrigin`: the window's address, always
  a page of this MatOS) and cleans it (`cleanMenus`, the rules of `Core/Integrations/AppMenus.cs`: 8 menus, 40 entries, 20 in a submenu, labels as text and cut, a link
  only a path of that origin, a command only of `[A-Za-z0-9._:-]`; `AppMenuTests` holds both together). **An installed app** opens in its window as `Pages/Apps/Open`, a page of
  MatOS that frames the app (the address Matcad serves for it): that page passes the menus on (`js/window-mode.js`, `iframe[data-app-menu-relay]`). When the app's frame has
  loaded it says hello to the app's origin (`data-app-origin`), takes the answer only from that frame and that origin, keeps it (the home screen's own hello comes only once
  the page and its frame have loaded) and gives it to the home screen with every link of the app turned into this window at that path (`/Apps/Open?id=<id>&path=<path>`,
  `ShellRules.WindowOf`); a chosen command goes back to the app's origin. The app answers only shells it trusts: its own origin and those of `data-app-shell`, which
  MatPlatform 2.5.0 writes from `MAT_FRAME_ANCESTORS` (MatOS's own addresses). The person must be signed in to the app in the frame, so the app and MatOS are of one site
  (one host or one domain), as for the frame itself. MatDrive is the first app with menus. While that window is in front the menus stand in the status bar beside the
  logo, in place of the window's name, the first one (the app's own) in bold; a click, Enter, Space or the down arrow opens one, the arrows move between them and in them,
  Escape gives the focus back, and the pointer moving to another one while one is open opens that one. The desktop in front has none. On a phone the status bar has no room:
  a menu button in the bar of the window (`data-win-menu`) opens all of them as one list, each under its name. **The settings first** (`Core/Integrations/SettingsMenu.cs`,
  drawn by `Settings/_SettingsTabs` on every page of the settings): *Settings* (About MatOS, Check for updates (on Updates the page's own button), Engines, the setup
  wizard), the page's own (`ViewData["AppMenu"]`: General *File, Save*; Engines; Nodes and a node), *View* (the parts, a check on the one shown) and *Help* (Getting
  started, Activity, the Task Manager).

## Bindings between the apps

The apps say what they **provide** and **consume** (capabilities, MatDesign docs/PLATFORM.md "Capabilities"); MatOS is the **broker** that connects them, with one
class for every capability and no code that knows an app (`Core/Integrations/BindingBroker.cs`):

- **After an install or an update** (`AppService.ConnectBindingsAsync`): the broker reads the app's `/api` (it waits up to a minute for a fresh app), binds what it consumes
  to an installed provider (`PUT /api/bindings/{capability}/{slug}` at the provider, `managedBy: matos`; a consumer keeps the provider it has), and binds the installed
  consumers of what it provides. Every app whose variables changed is deployed once more.
- **The variables** of a binding are kept in `AppBinding` (protected as a whole: they hold a key) and go, with `MAT_INTERNAL_URL` and `MAT_PUBLIC_URL` (only a real address),
  into the `.env` and the web service of the consumer (`ComposeFiles.Build(..., injected)`, `ComposeRenderer` adds `NAME: ${NAME:-}`); a variable of the catalog entry wins.
  A secret the provider does not hand out again (`{"isSet": true}`) is kept; one MatOS lost is renewed.
- **Uninstall**: the app's bindings are removed at their providers; the consumers of what it provided get another provider or lose the variables, and are deployed again.
- The job that connects the engines also binds every app again (`ConnectAllBindingsAsync`). A provider that is deployed again in that pass may answer other values
  afterwards (MatIdentity's issuer follows its new public address when a domain comes or goes): the broker waits until it runs and binds its consumers once more
  (at most two rounds); an install or update does the same. The tab *Connections* of an app's Manage page shows `GET /api/connections` of the
  app with what MatOS bound.
- **The engines are providers like any app** (docs/APP-MODEL.md step 5): MatIdentity (`identity.oidc`), MatSMTP (`mail.smtp`), Matcad (`web.route`) and MatAi (`ai.openai`) answer
  `/api/bindings`; MatOS provides `shell.embed` itself (`MAT_FRAME_ANCESTORS` for every app of the contract, `FrameLink`) and `notify` (`MATOS_NOTIFY_URL`,
  `MATOS_NOTIFY_TOKEN`, `NotifyLink`; the binding is the mark `InstalledApp.NotifySince`, "Notifications" below). What an app consumes comes from its catalog entry
  (`consumes`, for images that do not say it; the old keys `identity: {}` and `mail: {}` are read into it) and its `/api`, plus the implicit `web.route`.
- **Engines older than the bindings** keep working: the variables an earlier MatOS filled (`MATIDENTITY_*`, `MATSMTP_*`) are taken over as bindings at the app's next deploy
  (`BindingBroker.AdoptAsync`), and a binding whose provider is still installed but does not answer `/api/bindings` is kept. A new app gets such a binding only from an engine
  image with the bindings.
- What stays engine code in MatOS is the **setup of the engines themselves**: MatDock as the runtime, Matcad's domain, DNS account and wildcard route, Matddns' records,
  MatSMTP's first-run setup and sender domain (`MailLink.ConfigureRelayAsync`), MatOS's own sign-in and the issuer of MatIdentity (`IdentityLink`). MatAi
  needs nothing of its own: it provides `ai.openai` through its `/api` like any provider, and a binding is a client of its gateway (MatAi docs/ARCHITECTURE.md
  "Bindings"; the branch `feature/matai` with `ai: {}` and `AiLink` is superseded). An app that wants AI names `consumes: - capability: ai.openai`.

## The App Builder

A system app (an app of the home screen and of All apps, `s:builder` in `Support/Launcher.cs`, `/Builder`, administrators only): a person describes an app in plain words
(or starts from a template), plans it with the AI, the AI writes it, MatOS builds it into an image, tries it and installs it like an app of the store, and the person
keeps talking with the AI about it: asking ("why is the list empty?") or building ("add a field", "make the list sortable"). Every build is a new **version** with its
diff and its checklist, and any earlier version can be taken back. The pieces and who does what:

- **All AI goes through MatAi.** MatOS consumes `ai.openai` itself, as the consumer `matos-builder` (`BuilderAi.Consumer`), like it consumes `mail.smtp` for its mail (`Builder/BuilderAi`:
  `PUT /api/bindings/ai.openai/matos-builder` at the installed app that provides it, the values `MATAI_URL`, `MATAI_KEY`, `MATAI_MODEL` kept protected in `system.json`).
  MatOS never calls a provider of a model; without an app that provides `ai.openai` (MatAi, an engine since 2026-12-01, "MatAi") the builder says to set MatAi up
  (`/Engines?id=matai`). Which model and provider (an API key, the
  ChatGPT account, Ollama) is MatAi's business: its routing policies see the requests with the tag `app-builder`. An app may name a model MatAi lists (`GET /models`
  of the binding, the page Settings); MatAi's policies still decide.
- **The instructions are files** (`src/MatOS.Core/Builder/Instructions/*.md`, embedded, versioned with MatOS (`BuilderInstructions.Version`), `BuilderTests`): the role and
  the answer format, the stacks, the structure, security, the container, what an app may ask MatOS for (`options.md`), the screens, MatUi's rulebook, the logo and
  the icon, one file per capability of the family, how to answer a change, a change from the log of the installed app and a fix; for talk the format of a reply
  (`reply.md`), a question (`task-ask.md`) and a plan (`task-plan.md`). `BuilderInstructions` puts together what an app's switches and the task ask for; nothing else is sent.
- **The answer is text, not a compose file.** The AI answers a small manifest (name, tagline, category, accent, the port inside the container, where it keeps its
  data, its health path, its options, volumes and companions, a summary) and the files (`<<<FILE path` ... `FILE>>>`, `<<<DELETE path>>>`); `BuilderOutput` reads it
  and `BuilderChecks` refuses a path out of the tree, a file too big, a secret, a Dockerfile that asks for more than a build (privileged, the host's network, the
  Docker socket). **The compose file and the catalog entry are MatOS's** (`BuiltEntry`): the service from the image, its data on a volume, the capabilities the
  person switched on, and what the manifest may ask for (below). The AI never chooses ports on the host, mounts, images or privileges.
- **What an app may ask for** (`options.md`, `BuilderOutput.NormalizeExtras`): `options` (settings it reads from environment variables: text, number or secret, at most
  12, never a key MatOS, a binding or a companion sets; a number's default a whole number) become **variables of the entry**, asked at the install (page Review;
  a required one is checked there and never written into the entry, so an update that adds one cannot fail on it) and changed later on the page Settings (the
  installed app is deployed again; a secret is generated when left empty); `volumes` (at most 4 folders of its own, a plain name at a path that is not in or
  over the data folder, the source or the system) become named volumes and data folders; `companions` from a **fixed list** (`BuilderCompanions`: PostgreSQL 17 and
  Redis 7, pinned images, a volume each, PostgreSQL's password a hidden generated variable `MADE_POSTGRES_PASSWORD`, the app waits for a healthy database) give the app
  `POSTGRES_*`/`DATABASE_URL` or `REDIS_URL`; `healthPath` is asked by the smoke test. What does not fit is left out with a note in the log.
- **The conversation** (`BuilderConversation`, entity `BuiltMessage`). The page of an app is a conversation: what the person asked and what came of it, in the order
  of their time — a version (the prompt, the AI's summary, its checklist) or a message (a question and the AI's reply). The composer **builds** (a new version),
  **asks** (a reply in words, nothing changes; `reply.md`: a `REPLY`, up to five `QUESTION`s with suggested answers the page shows as choices, and `SUGGEST`ions the
  page shows as chips that build them) or, for an installed app, **fixes from its log** (the last lines of its container's log go to the AI with the request,
  `BuilderTask.Log`; the text in the box goes with it, `?handler=Fix`).
  **It is a chat** (owner, 2026-12-03: "I must scroll first"): the page fills the height of the window, the turns scroll in an area of their own above the composer,
  which is **always at the bottom**; the area opens at the newest turn and follows what grows at its end (the AI's words, the files it writes, the keyboard of a
  phone) while the person is there; reading further up they get *Jump to latest* (*New words below* while the AI writes). Newest-at-the-bottom was chosen over
  newest-on-top: a turn reads question, answer, version; the AI's words grow downwards; every chat works so; and the thumb and the keyboard are at the bottom.
  The composer: Build or Ask are two real radios (it works without the script), **Enter sends** (Shift+Enter a new line; on a touch screen Enter is a new line and
  the button sends; Ctrl or Cmd+Enter everywhere; never in the middle of a word an input method composes), the box grows with the text, the chip of the model opens
  a menu of the models MatAi lists (`GET /api/builder/{id}/models`, asked after the page has loaded; `?handler=Model`, `BuilderService.SetModelAsync`: only the
  model, the entry does not name it), and *Fix from its log* sits beside it. The draft and its mode are kept for the tab (`sessionStorage`) until they are sent,
  and the place in the conversation over the reloads of the live view. A person's turn is a bubble on the right, the AI's plain text on the left under its mark
  (*Copy the answer*); its questions, a version and the AI at work are cards of their own, and a version folds its checklist into one line while all is well.
  In a window under 520 px high the page scrolls as any other and the composer stays at the bottom of the screen. The list of built apps is a gallery of cards. A new app is **planned first** by default (New: *Plan it with the AI first*): the AI answers a short plan and its questions; the person's answers
  and the plan go with the description into the first version (`BuilderPrompts.PlanContext`). Every request carries the conversation so far, newest last, at most
  6000 characters (`BuilderConversation.History`), so "like before" means something. Answered questions keep their answers (`BuiltMessage.Answers`) and close.
  A version taken back counts as work on the app too (`BuilderService.Engaged`): nothing else is asked meanwhile. A restart fails what was waiting or being written. `builder.json` in the volume keeps the conversation too.
- **Live** (`BuilderLive`, a singleton; `GET /api/builder/{id}/live`, `js/builder.js`): while a job of the builder's lane works on an app, the page shows the step
  (Writing, Fixing, Building, Trying, Planning, Answering), the AI's words as they stream in, the summary and the files it writes (`BuilderStream.View` reads the
  answer while it is written; a caret blinks while the words come in), and the log of the job below. **Stop** (the send button of the composer meanwhile) cancels the job's work (or takes a waiting one off the queue): the version or the answer ends as
  *Stopped by you*, the app stays as it was. The page reads itself again when the work starts and when it ends.
- **Tried before it counts** (`BuilderSmoke`): after `docker build`, the image runs once in a throwaway container `matos-try-<slug>-<n>` on MatOS's shared network,
  with its companions, volumes of its own and the defaults of its options (no bindings: a built app starts without them), and MatOS asks its health path (2xx within 75
  seconds) and `/` (below 500). An app that stops, does not answer or answers `/` with an error goes back to the AI **with its log**, like a failed build. Everything it
  started is removed whatever happened (label `matos.builder.try`). Each version keeps its **checklist** (`BuildCheck`: the source, the image and its size, it starts,
  it answers its health path, the start page works, the icon) and how often the AI fixed it. Outside Docker (local development) the HTTP checks are skipped. A manifest
  of before the health path existed is asked `/` only.
- **Source and versions live in a volume of the app** (`<prefix>-<slug>-source`, made through MatDock, `managedBy: matos`): every version is a zip
  (`versions/<n>.zip`, the whole tree) and `builder.json` holds the prompts and the versions. The app's container mounts it read-only at `/source`, so a backup of
  the app (a bundle of its volumes, the backup plans) holds the source with the data, and a restore brings both back. MatOS keeps the list in its database
  (`BuiltApp`, `BuiltVersion`: prompt, summary, files, state, job). The diff of two versions is read from their zips (`TextDiff`).
  **Decided by the owner (2026-11-30): "Own volume, MatGit later".** The volume stays the source of truth, because it works without anything else installed and is
  backed up with the app. A later stage mirrors every app into a repository of MatGit, one commit per version, when MatGit is installed. MatGit is never required,
  and the mirror never replaces the volume.
- **The build runs in Docker, never in MatOS.** A job writes the files of a version into a temporary folder, adds what MatOS gives (MatUi's files when the look is
  MatUi) and runs `docker build` (MatOS speaks to Docker directly inside a job, as it pulls images before an install: MatDock has no build yet). The image
  `matos-made/<slug>:<n>` stays on this machine (`pull_policy: never`), so a built app runs on this machine only. A refused source, a build that fails or a start that
  fails goes back to the AI, at most three times (`BuilderRules.MaxFixes`); then the version is *failed* and the app stays on the one before. After a build the images
  of old versions are removed (the newest three, the one in use and the one installed stay, `BuilderRules.ImagesToPrune`); an old version is built again from its zip
  when it is used.
- **Installed like any app.** The entry `made-<slug>` (`x-matos.madeHere: true`) is written to `/data/builder/catalog`, the third source of the catalog, which the
  store does not list. Before the first install the person sees what will be installed (the entry, the compose file, the image, the volumes, the capabilities) and
  installs it from there: `AppService` as for the store (the route through Matcad, the bindings, the data volume, the backup plans). A new version of an installed app
  is applied as an update of it (`AppJobs.Update`): only the image changes, and compose skips the pull of an image that is only on this machine. The installed app runs
  `BuiltApp.AppliedVersion` (its entry names that image; an app whose install failed takes every new version at once, so Retry installs the fixed one); with *Apply new versions at once* off (page Settings) a new version waits, the head of every page offers
  *Apply version N*, and the page Entry shows how the entry changes. *Use this version* takes an earlier one back and applies it (its image, or a build from its zip).
  On a machine whose address pools are used up `MatOS__BuilderSubnets` gives each built app a /24 of its own.
- **The workspace** (`Pages/Builder`, `BuilderPageModel`, `_BuilderHead`): every page of an app has the same compact head (the icon, the name, the state; the one
  everyday action, Open or Review and install; the menu More with the app's page, Back up, All built apps and, last and apart, Remove; Apply when a version waits) and five tabs: **Conversation** (`App`), **Files** (the tree of any built version, a file shown, *Ask about this file*, the zip:
  `GET /builder/source/{id}/{n}`), **Versions** (each with its prompt, summary and checklist; any two compared on `Version?n=&from=`), **Settings** (name, tagline,
  description, category and colour the person sets — `BuiltApp.LocksJson`, laid over the AI's manifest where it is shown and in the entry, never written into it, so
  an empty field gives the AI's value back —; the model; whether
  new versions are applied at once; an icon of the person's (an SVG `SvgIcon` checks, kept by every version, `IconLocked`); the switches of the family, a change of
  which asks the AI for a version that switches them, `BuilderRules.SwitchPrompt`; the values of the options of the installed app) and **Entry** (what MatOS writes:
  the containers, volumes, options and capabilities in words, and the entry itself).
- **Templates** (`BuilderTemplates`): eight starting points on the page New (a recipe box, an inventory, a habit tracker, a task board, a form and its answers, a link
  page, a dashboard of an API, a website): plain data that fills the description, the stack and the switches; the AI writes every app from its words.
- **Two lanes.** The jobs run one after the other because Docker work on one host must not overlap; the AI may write for minutes, so a build job (and an answer of
  the AI) runs in a lane of its own (`JobLane.Builder`), and what it deploys is queued in the main lane. One thing at a time per app: while the AI works on it, the
  composer offers Stop instead of Send and stays, so the person can write the next message meanwhile (Enter sends nothing until the AI is done).
- **Mattiverse on request**, per app: the look of MatUi (the toolkit's files beside the source, its rulebook in the instructions), the sign-in through MatIdentity
  (`identity.oidc`), MatAi (`ai.openai`), mail through MatSMTP (`mail.smtp`), notifications (`notify`) and the platform contract (`platform: true`: `/api`, launchers and
  widgets on the home screen). Without a switch the app is a plain app that does all of it itself.
- **Safety**: administrators only; the generated code runs in its build containers and in its own container with nothing but its bindings; the icon is an SVG that
  `SvgIcon` checks (no script, no events, no outside references) and MatOS serves it with a sandboxing policy.

- **What was checked** (2026-11-30): the whole of stage 1 in the browser against the dev stack with a stub of MatAi (`tests/e2e/builder-stub`: it provides
  `ai.openai` like MatAi and streams canned answers; the first answer lacks its icon, so the refusal and the fix run too), and the .NET template of the instructions
  (Program.cs with the sign-in, mail, data protection and the headers, the Dockerfile with MatUi's files) built and run in Docker. Not yet with a real model.
- **What was checked of the rework** (2026-12-02, `MATOS_E2E_ONLY=builder` with the stub): a template, the plan streamed live and its question answered, a refused
  answer and a failed smoke test fixed, the checklist, a question answered with a suggestion that builds, the options and the volume at the review and on Settings,
  a name of the person's kept, a version waiting and applied, the files and the zip, two versions compared, a slow answer stopped, the workspace light, dark, on a
  phone and in a window of the home screen. Companions are checked by the unit tests (the entry) only. Not yet with a real model.
- The App Builder gives an app MatOS's own copy of MatUi (`wwwroot/matui`, `scripts/update-matui.ps1`), so a built app is as new as the toolkit of MatOS.

**Stages.** 1 (built): describe, write, build, review, install, open, prompt again with versions, the diff and undo, back up, remove; the switches; the
instructions. 2 (built 2026-12-02): the conversation (ask, plan first, suggestions, memory), live with Stop, the smoke test and the checklist, options, volumes and
companions, the workspace (files and the zip, versions compared, settings, the entry), templates, versions that wait, the log of the installed app to the AI, old
images pruned, the model chosen per app. Next: take a built app back from its volume after a restore on another MatOS (`builder.json`); the mirror in MatGit when
it is installed (a repository per app, a commit per version with the prompt as its message; the volume stays the source of truth), the build through MatDock (and
so on the nodes), agents with tools (the AI reads the files it needs instead of being sent the whole tree), a preview address of a version before it is applied.

## What is deliberately not here

- **No `mssql-server` / `pgadmin` service.** The project template names them; with SQLite neither is needed. The release
  stack is the single service `matos`; the dev stack adds a SQLite web viewer.
- No management of the Docker hosts beyond what an app needs (the nodes are MatDock's environments: "Nodes" above), no terminal (the older matOS desktop / MatDock).
  The volumes and their files are here since 2026-11-27 ("Volumes and the file explorer"), through MatDock; the networks of the apps since 2026-12-04 ("Networks"), only
  as far as the apps need them (which app sees which), through MatDock.
- No deep integration of alternatives (Nginx Proxy Manager, Portainer): they are installed as plain apps.

## MatIdentity, the single sign-on

MatIdentity is an engine (the fourth line of the first start, `core: true`), and **MatOS manages all of it**. People, groups and who may open which app live in
MatIdentity; MatOS administers them in its area **People** (below) and MatIdentity's own pages do the same.

- **Its address.** MatOS gives MatIdentity its public address as the fixed issuer (`MATIDENTITY_ISSUER`: the route of the proxy, else this host and
  its port). Inside Docker the apps reach it as `http://<project>-matidentity-matidentity:2300` (`MATIDENTITY_INTERNAL_URL`); MatIdentity names the public
  address in its discovery document whichever way it is read, so the browser always goes to the public one.
- **On this computer alone.** With no domain and no address of this machine in the settings a browser has two names for it, `localhost` and `127.0.0.1`, and takes them for two
  sites: MatIdentity refuses an app that comes from the name it was not registered at, the answer of the sign-in does not find the cookie of the app, and a frame gets no
  cookies at all. So the sign-in and the apps have **one** name, `SystemConfig.LocalName`: `127.0.0.1`, set by the first start, which goes on there (Welcome). The login page
  moves a browser that came as `localhost` to it (`SetupFlow.SignInLoopbackOf`; a shortcut and the Windows installer open `localhost`), and an app with the one sign-in opens at
  the name the sign-in has, whichever one MatOS is open at (`AppAddresses.OpenHost`). A MatOS set up before, and one whose MatIdentity was there before the first start went on
  (`SetupFlow.LocalNameOf`), has no `LocalName` and stays at `localhost`: MatIdentity's address is the issuer of every sign-in there. Where MatOS is open at another site than
  the sign-in, such an app opens in a new tab and says why (`FramePolicy.SignInElsewhere`): that MatOS at `127.0.0.1`, any MatOS open at the IP address of a machine whose
  settings name it `nas.local`, and one open over `http` while the sign-in is behind HTTPS. "Such an app" is one a person gets into only through the one sign-in
  (`BindingBroker.UsesSignInAsync`): MatIdentity, a Mat app (`platform`), an app opened at its `ui.signIn`; Paperless-ngx with its own form opens as before.
  The price of `127.0.0.1`: a browser makes and uses passkeys and security keys only for a name, never for an IP address, so there the second step is the authenticator app
  (`AccountSecurity.NoPasskeys`, the tab *Security* says so) until MatOS has a domain or a free address.
- **The apps.** An app that consumes `identity.oidc` (its catalog entry, or its `/api`) is bound by the broker: MatIdentity makes the client (id = the slug,
  `managedBy: matos`, redirect addresses for every public address of the app, the back-channel logout at its internal address) and answers the `MATIDENTITY_*`
  variables (MatDesign docs/PLATFORM.md "`identity.oidc`"); the binding is removed with the app. When MatIdentity is installed (or removed) the apps that are there are
  bound (or lose it) and redeployed; *Connect again* on the Engines page does it for all.
- **Back-channel logout.** Signing out at MatIdentity (or an administrator ending a person's sessions there) ends the person's sessions in every app: MatIdentity
  posts a signed logout token (OpenID Connect Back-Channel Logout 1.0) to the client's `backchannelLogoutUri`. MatIdentity registers it for every bound app as the
  app's **internal** address on the shared network, `<consumer.internalUrl><backchannel>` (the param, default `/signout-backchannel`), since it calls it server to
  server; an app without a web service or port gets none. The
  apps on MatPlatform 1.4.0 answer it (MatDesign `src/MatPlatform`, `IMatIdentitySessions`); an older app answers 404 and keeps its session until it expires.
  MatOS registers its own as `http://<its container>:<its port>/signout-backchannel` (`SelfBackchannelLogoutUriOf`; none when it runs outside Docker).
- **MatOS itself** is the client `matos` (it may call every app). The person who set MatOS up becomes a person of MatIdentity with the same e-mail and password once it is connected (`OwnerHandover`, "The first start"). The login page goes straight to MatIdentity when it is connected and the person who set MatOS up is there (`?local=1`
  keeps the local form); `/Account/External` turns the answer into a session: the person is found by `sub` (`User.ExternalSubject`), else by the user
  name, else created, and the role follows the claim `role`. Signing out ends the session at MatIdentity too. The OpenID Connect options are read from the
  settings when they are built, so nothing needs a restart (`MatIdentitySignIn`). **The sign-in follows MatIdentity's address:** MatIdentity's issuer is its public
  address (the address of this machine with its port, or its name under the domain), so an install or an update of MatIdentity registers MatOS again
  (`IdentityLink.ConnectSelfAsync`). The login page first checks that the discovery document and the keys can be read (`MatIdentitySignIn.ReadyAsync`); when not,
  and MatIdentity answers, MatOS registers itself again and the page comes once more (`?reconnected=1`; the sign-in of a request is set up when it begins);
  a MatIdentity that does not answer leaves the settings alone and the page offers the local sign-in with a message instead of an error. The session keeps the claim `sid` of the ID token (`UserSession.IdentitySessionId`);
  `POST /signout-backchannel` (`Infrastructure/BackchannelLogout.cs`, anonymous, no anti-forgery) checks the logout token (`Core/Auth/LogoutToken.cs`, the same checks
  as MatPlatform's: signature with the keys of the handler's discovery document, `typ` `logout+jwt`, `iss`, `aud` = `matos`, `iat` at most five minutes old,
  `exp`, the back-channel event, `sub`/`sid`, no `nonce`, a `jti` replay cache in memory) and ends the sessions (`SessionService.EndIdentitySessionsAsync`): with `sid`
  the sessions that began with it, with `sub` alone every session of the linked user, local ones too. Sessions live in SQLite and the cookie is checked against
  its session on every request, so the next request is signed out. `200`; `400` for an invalid token; `404` while MatOS is not connected; `no-store`.
- **People** (MatDesign docs/ACCESS.md, PLATFORM.md "People, permissions and quotas"). `/People` (administrators) is a front end of MatIdentity, MatOS keeps no people
  of its own there: `Core/Integrations/MatIdentityPeople.cs` speaks SCIM 2.0 with MatIdentity (`/scim/v2`: users, groups, the extension `urn:mat:scim:schemas:extension:access:1.0`
  with the grants and what a person ends up with per app) and `/api/v1` (the apps with their roles, permissions and quotas; the actions on a person), with MatIdentity's key,
  naming the person who acts (`X-Mat-Actor`). The pages (the owner, 2026-12-02: "the whole People area is thrown together ... why do I not see which groups he is in?
  a full rework"; built like the page of an app, LIST-01: a list, a page to look at, a separate form):
  - *People* (`/People`): the list with its toolbar (search, also by group; the filters Group with "No group", App, Status, Role; sort by name, user name, status,
    groups, added) and pager. A row: avatar, name and e-mail, the **groups as tags** (also on a phone), how many apps the person uses (an app open to everyone does
    not count), the role, the state (Active or Disabled, *Not confirmed* beside it); the name opens the person, the pencil the form.
  - *Person* (`/People/Person?id=`, `PersonModel`): the head of an app (`mv-apphero`) with the avatar, the state and the role, the e-mail, a line with the user name,
    the **groups as links**, the apps and the day added; *Edit*, *Groups* and a menu with the actions on the account (the invitation, a link for a new password,
    count the e-mail as confirmed while it is not, unlock, reset the second step, sign out everywhere), *Deactivate*/*Activate* (one PATCH of `active`) and *Delete*.
    The tabs: *Overview* (the details with the person's MatOS account, `UserService.GetByExternalSubjectAsync`; the groups; the apps), *Apps* (every app: whether,
    through what, the groups as links, the role, the rights and quotas; each opens Access), *Groups* (the groups with Remove beside each row, and *Add to groups*: a
    picker of the toolkit). **Joining or leaving a group is one PATCH per group** (`AddMembersAsync`, `RemoveMemberAsync`), the person's form is not sent again.
  - *Edit* (`/People/Edit[?id=]`): the form only: the person, the account (switches Active and Administrator), the password (a new person: an invitation, the
    default, or a starting password; a person who is there: only when *Set a new password* is ticked), the groups of a new person (a picker); Save, Back, Delete. A new
    person lands on their tab Apps.
  - *Groups* (`/People/Groups`): the list with its toolbar (search, also by member; sort by name, members, apps) and pager: the members as avatars, the apps as tags.
  - *Group* (`/People/Group?id=`, `GroupModel`): the head (a group tile, what it gives, members, apps), *Add people*, *Rename* and a menu with Delete; the tabs
    *Members* (each member as a person with avatar and state, Remove beside the row, a search from ten members on, *Add people* with a picker; one PATCH) and *Apps*.
  - *GroupEdit* (`/People/GroupEdit[?id=]`): the name (a rename is one PATCH of `displayName`, `RenameGroupAsync`) and the first members of a new group; Delete.
  - *Access* (`/People/Access?person=|group=&app=`): what a person or group is given in one app, *given directly* (whether at all, the role, the permissions, the
    quotas with their unit and No limit on one line, the usage the app reports at `/api/quotas/{subject}` as a meter, `PlatformClient.GetQuotasAsync`), beside it
    **what the person ends up with** (through what, the role, the rights, the quotas) or, for a group, the members who get it.
  - *MatOS accounts* (`/Users`, `/Users/Edit`): MatOS's own accounts (the local administrator, the way in when MatIdentity is down), each saying whether it signs in
    locally or through MatIdentity (then linked to its person); Delete is on the form.
  The groups are shown everywhere a person is (the row of the list, the head and the tab of the person, the members of a group). `Pages/People/PeopleView.cs` has
  what the pages share (the state as a pill, the avatar in one of the twelve hues of the app icons, why a person may use an app with links to the groups, the line
  of a group, the icons of the apps, the person who acts). Every form is drawn from what MatIdentity keeps of the app, which it read from the app's `/api`: **no page
  knows an app**. Without MatIdentity the area says what is missing. Later, with MatIdentity's go (its own repository): a read-only `signIn` object in the access
  extension of a person (last sign-in, locked, invited, the second step), so the menu offers Unlock, the invitation and the second step only where they mean something.
- **What each person sees.** `PersonAccess` asks MatIdentity (SCIM) which apps a person may use and their role in each, and keeps it a minute (the People pages forget
  it after a change). The home screen and the list of apps show a person only those apps (an app that does not sign in through MatIdentity stays, it has users of its own),
  `/Apps/Open` refuses the others, and the launchers and widgets follow the person's role in the app: `roles` of a contribution decide when the role is known, `admin` is
  the app's first role (`ShellRules.Sees`). An administrator of MatOS sees every app; a local account and a person MatIdentity says nothing about see what
  they always saw (the rules of `audience`).
- **Manage.** An app with `platform: true` gets the tab *Manage*: `PlatformClient` reads its MatApiDefinition (`GET /api`) and its values with `MAT_API_KEY`,
  and the page draws its pages (tiles, settings form, buttons) with MatUi without knowing the app.
- **MatOS's sign-in looks like MatOS** (the owner, 2026-11-27: "I do not want to SEE that it is MatIdentity, but a normal login on MatOS; in the apps it is then
  *Sign in with MatIdentity*"). The single sign-on stays: the person still signs in **at MatIdentity**, so its session lets the apps in without a password. But
  MatIdentity draws the sign-in of MatOS's client in the look of MatOS (MatIdentity docs/ARCHITECTURE.md "Branded sign-in"): `IdentityLink.BrandSelfAsync`, after
  every registration (`ConnectSelfAsync`: the first start, *Connect again*, an update of MatIdentity, the rename follow-up, a new address on the login page) and
  when the instance name changes in the settings, sends `branding` on MatOS's own client: the instance name, the accent `Ui.App.Accent`, `hideIdentity: true`,
  the planet `img/logo.svg` and the light picture of the default wallpaper `img/wallpapers/orbit-light.jpg` (one picture for both themes; `SelfBrandAssets`,
  registered by `Program.cs`). It asks first (`GET /api/v1/clients/{id}`): a MatIdentity without the field `branding` is older and gets nothing (its status still says
  `apiVersion: 1`, so the field is the gate), and the brand is sent only when it differs (`IdentityBranding.Payload`; a picture whose `?v=` is the hash of MatOS's
  bytes is left out). A failure is a line in the log; the sign-in works without the look. So a person who signs in sees: `/Account/Login` (no page in between, it
  sends them on to MatIdentity with the `returnUrl`) → MatIdentity's page with the planet, "Sign in to MatOS", the wallpaper, no word of MatIdentity (also
  Forgot → the mail → Reset) → back in MatOS. The local form (`?local=1`, and the page while MatIdentity does not answer or the person who set MatOS up still
  waits for it) is not advertised and does not name MatIdentity either ("Single sign-on", "The sign-in does not answer right now"). **The sign-out** sends the
  id token of the sign-in as `id_token_hint` (`External` keeps it in the session cookie, `Logout` hands it to `MatIdentitySignIn`), so MatIdentity ends its
  session without a confirmation page of its own, and ends on MatOS's `/Account/SignedOut` ("You are signed out", *Sign in again*); a session from before this
  has no token and MatIdentity asks once. **The apps are unchanged:** their sign-in is MatIdentity's own look ("Sign in with MatIdentity"), and an app opened from
  MatOS starts at its `ui.signIn` (`AppService.StartPathAsync`), finds MatIdentity's session and lets the person in without a click. An administrator still sees
  MatIdentity as an engine in *System* and the settings.
- **The second step** (the owner, 2026-11-27: a person sets up their own second step from MatOS). It lives in MatIdentity and only there: MatOS builds no TOTP,
  recovery codes or passkeys of its own, and without MatIdentity there is none. The account has the tab *Security* (`/Account/Profile?tab=security`, also *Second
  step* in the menu of the person on the home screen and in the shell); `Core/Users/AccountSecurity` decides what it says. A person who signs in through MatIdentity
  (`User.ExternalSubject`, MatOS connected: `SystemConfig.Identity`) gets what a second step is and *Set up or change the second step*, MatIdentity's own
  `/Account/Security` below its public address. A local account beside the single sign-on is told that the second step comes only with an account there; without
  MatIdentity the tab says MatOS has no single sign-on yet (an administrator gets a way to the engine). No button leads nowhere. Whether the step is on is not shown:
  MatIdentity does not say (neither SCIM nor `/api/v1`), and its page does. **Always a new tab, never the window of the home screen:** the
  person sees the address of the page they confirm with their password, and making a passkey in a cross-origin frame needs a recent browser. **Signing in with a
  passkey works in the window of an app:** its frame (`Pages/Apps/Open`) has `allow="publickey-credentials-get *; publickey-credentials-create *"`. The `*` is
  needed: the app sends the person on to MatIdentity in the same frame, and without it the permission is only for the origin of `src`. **The tab Password** says which password it is: for a person of MatIdentity, *Change your
  sign-in password* links MatIdentity's `/Account/Profile?tab=password` (the password they sign in with), and the form below is MatOS's own password, which only works
  while MatIdentity does not answer (the local form) and leaves the sign-in password alone; a person who came through MatIdentity has no password of MatOS
  (`FindOrCreateExternalAsync`) and gets no form (a post of it goes back to the tab). A local account keeps the form as before (the person who set MatOS up and waits
  for MatIdentity: it gets the new password too, `OwnerHandover`). **In MatOS's look:** both links carry `?brand=<MatOS's client id>` (the brand MatOS gives its
  sign-in, `SelfBrand`), and MatIdentity shows its account pages for such a link in that look (MatIdentity docs/ARCHITECTURE.md "The account from a link of the app",
  its layout `_BrandedAccount`): MatOS's name, logo and accent, *Back to MatOS*, the tabs of the account, no menu and no word of MatIdentity; the authenticator app
  names MatOS. MatIdentity takes that brand only from the link, never from the cookie of a sign-in, so its own account stays its own; an older MatIdentity ignores
  `brand` and shows its own shell, which still works.

## MatSMTP, the mail relay

MatSMTP is the fifth engine (the card of the wizard before MatAi's, `core: true`): every app that sends mail hands it to MatSMTP, and MatSMTP delivers it through the account set
in its own UI. **MatOS manages the connection**; the account, the rules and the queue stay in MatSMTP's pages (MatDesign docs/PLATFORM.md "Mail through MatSMTP", the
API in [ENGINES.md](ENGINES.md)).

- **Its setup.** The catalog entry generates `MATSMTP_API_KEY` and the administrator's password (`MATSMTP_ADMIN_PASSWORD`); after the install `MatSmtpProvisioner` sets
  `setupCompleted` and the domain of the senders (the domain of the wizard). Only the submission port is published, for devices in the network; the SMTP port of the apps is
  reached on the shared network only, so MatSMTP is never an open relay.
- **The apps.** An app that consumes `mail.smtp` (its catalog entry, or its `/api`) is bound by the broker: MatSMTP makes a relay user (id = the slug, `managedBy: matos`,
  the sender `<sender>@<domain>` as the only allowed one) and answers the `MATSMTP_*` variables (its container name, port and TLS mode, the user, the password once, the
  sender; MatDesign docs/PLATFORM.md "`mail.smtp`"). MatOS keeps the password and asks for a new one only when it has none. Without MatSMTP the variables are emptied and
  the app sends its mail itself; the relay user is removed with the app. When MatSMTP is installed (or removed) the apps are bound (or lose it) and redeployed.
- **The apps' side.** With the variables set an app sends all its mail through MatSMTP and shows its own SMTP settings as fixed (in its pages and with `fixed: true` in its
  `/api/configure`, which the Manage tab draws as disabled fields and never sends back). MatPlatform 1.3.0 (`MatSmtpSettings`) does this for the .NET apps.
- **MatOS itself** consumes `mail.smtp` like every app, for its notifications (below, "Notifications"): after MatSMTP's install `MatSmtpProvisioner` asks for MatOS's
  binding through the same `PUT /api/bindings/mail.smtp/matos` (`managedBy: matos`, the parameter `sender: matos`, so it sends as `matos@<domain>`), and
  `Core/Notifications/MatOSMail.cs` keeps the values protected in `system.json` (`ProtectedSecrets["mail.smtp"]`; MatOS is no installed app, so there is no
  `AppBinding` row). The mail is handed to MatSMTP on the shared network (`System.Net.Mail`, STARTTLS when MatSMTP names it; MatSMTP's implicit TLS inside Docker is not
  spoken yet); a refused sign-in asks for a new password once. **MatSMTP is the only way MatOS sends mail**: there is no SMTP setting of its own, and without
  MatSMTP there is no mail (the list and push still work). It writes to the person's address: their own in the rules, else, for an administrator, the address of the
  screen "Notifications / mail" of the first start (`SystemConfig.AdminEmail`), else the user name when it is one.

## MatAi, the AI of the apps

MatAi is the sixth engine (the owner, 2026-12-01; `EngineIds.MatAi`, `core: true`, role `ai`, the last of `EngineIds.All`): every app that wants AI gets a client of
its OpenAI-compatible gateway, and the providers, models, routing policies and costs stay in MatAi's own pages. From 2026-11-29 it was an app of the store that the
first start installed (`app:matai`); it became an engine because MatOS needs it itself (the App Builder) and every app that consumes `ai.openai` depends on it.

- **No client of its own.** Unlike the other five, MatOS has no REST client for MatAi and invents no endpoint: everything goes through the platform contract, its
  `/api` (MatDesign docs/PLATFORM.md, contract 2; [ENGINES.md](ENGINES.md) "MatAi"). The broker binds `ai.openai` (`PUT /api/bindings/ai.openai/<consumer>`, the
  values `MATAI_URL`, `MATAI_KEY`, `MATAI_MODEL`), MatOS binds its own `/mcp` to `ai.tools` (`ToolsLink`), and the state of the engine in Settings, Engines and its
  window is its definition (`GET /api`: its version, the version of the contract; `Support/EngineOverview.StatusAsync`). It has no provisioner: the connection of
  the engines gives it its sign-in (`identity.oidc`), its mail (`mail.smtp`), its route and `MAT_FRAME_ANCESTORS` like every app.
- **Installed last**, after MatIdentity and MatSMTP, so both are there when it is deployed; in the first start in phase 1 after MatSMTP (`SetupPlan.FirstEngines`,
  "The first start"), in the wizard as its own card (`InstallMatAi`, `WizardSelection.AiAppId`).
- **An install from before** (an app of the store, `IsCore` false, role `app`) is the engine as it is: engine-ness is the catalog id (`EngineIds.IsEngine`), and the
  migration `MatAiEngine` sets `IsCore` and the role of that row, so it is not removed like an app and is not installed a second time. A MatOS that has no MatAi
  yet shows it as *Not installed* under Settings, Engines and in its window (`/Engines?id=matai`, *Install MatAi*), and the wizard offers its card, the way MatSMTP
  came to the MatOS installs that were set up before it.
- **Not in the store** any more (an engine, `Store/Index` lists no `core` entry); the App Builder and its error say to set it up there (`/Engines?id=matai`).

## Renamed from Mattiverse

MatOS was called **Mattiverse** until 2026-11. Everything was renamed (projects, namespaces, image `ghcr.io/real-ttx/matos`, compose, variables, the mark on what is
written to the engines), but an install of Mattiverse keeps working: what it persisted or sent over the wire under the old name is still accepted. The old names are in
one place, `Core/Configuration/Mattiverse.cs`; the mark is `Core/Owner.cs`. Accepted from before, and why:

- **The data volume.** At its first start, before the options and the database are used, MatOS takes over the volume (`Configuration/RenameUpgrade.cs`, called from
  `Program.cs`): `mattiverse.db` (with `-wal`, `-shm`) becomes `matos.db` when there is no `matos.db` yet (an empty one, which a SQLite viewer on the same volume
  creates, does not count), and the move is logged. The volume itself has a new name; the
  README ("Upgrading from Mattiverse") copies it once.
- **The names the apps run under.** The shared Docker network and the prefix of the compose projects stay `mattiverse` for an install of Mattiverse (its database or its
  `system.json` was there, or apps are in `mattiverse-` projects), otherwise its apps and engines would be left on another network and in projects nobody knows; a new
  install is `matos`. They are fixed once in `system.json` (`naming`) and every consumer reads them through the options (`MatOSOptions.NetworkName`, `ProjectPrefix`); an
  explicit `MatOS__NetworkName` / `MatOS__ProjectPrefix` still wins.
- **The options.** The section `MatOS` (`MatOS__X`) and the old section `Mattiverse` (`Mattiverse__X`) both bind; `MatOS` wins (`Configuration/MatOSConfiguration.cs`).
- **The Docker labels.** New containers carry `matos.managed`, `matos.app`, `matos.instance`, `matos.service`. The containers of an upgraded install carry `mattiverse.*`
  until they are deployed again, so everything that reads labels asks for both (`docker ps` cannot OR two filters: one call per set, merged by id).
- **The catalog block.** A catalog file is `x-matos`; `x-mattiverse` (a catalog copy in `/data/catalog`, the compose file of a stack Mattiverse gave MatDock, which
  `AppReconciler` adopts) is read the same way, and `x-matos` wins when a file has both. What MatOS writes (the compose file of an app, the stack in MatDock) carries
  `x-matos`, in the place of the old block.
- **`managedBy`.** What MatOS writes to an engine carries `matos`; every ownership check (what it may change or delete: routes and providers in Matcad, sources, domain
  groups and rules in Matddns, stacks in MatDock, clients in MatIdentity, relay users in MatSMTP, the bindings of the broker) accepts `matos` and `mattiverse`
  (`Owner.IsOurs`). A removal that names the mark (MatIdentity, MatSMTP, the bindings) tries `matos` and then `mattiverse`. The next write gives an object the new mark.
  The engines are not changed: they show `mattiverse` as their badge and other values as they are (*Managed by matos*).
  Where an engine compares the mark itself, mixed marks would break things, so the old marks are replaced once (below, *The engines follow*): MatDock backs up
  with a schedule for all apps only the stacks whose mark is the schedule's, and Matcad turns a route made through `/api/v1` into the `web.route` binding
  of an app only when both carry the same mark (`ProxyPublisher.PublishAllAsync` gives such routes the mark of MatOS before the broker binds them).
- **The things it named.** The Matcad provider *Mattiverse DNS*, the Matddns source *Mattiverse public IP* and its domain group *Mattiverse* are taken over (by their id)
  and renamed, so no second one with the same records is made; only those that carry the mark of MatOS.
- **Its own address.** MatOS's host under the domain is `matos.<domain>`. The route and the record of `mattiverse.<domain>` carry the old mark, so the next publication
  removes them like anything MatOS does not want any more; the redirect addresses in MatIdentity drop the old host (unless a person still comes from it).
  The container is `matos` now (it was `mattiverse`); on the network of an install of Mattiverse it also answers to its old name (`mattiverse`, `mattiverse-dev`;
  `DockerService.ConnectArguments`: `--alias`), so Matcad's route and MatIdentity's back-channel address keep reaching it until they are written again.
- **The engines follow** (`Configuration/RenameFollowUp.cs`). An install of Mattiverse is marked once (`naming.finishRename`); at every start while the mark is there
  a job waits for the engines (up to ten minutes; MatDock and Matcad must answer, else the next start tries again) and then: gives the stacks and schedules of
  Mattiverse in MatDock the mark of MatOS together (written back as they are, `deploy: false`), connects the engines again (`AppJobs.ConnectEngines`: MatOS's own
  route to the container `matos` under `matos.<domain>`, the DNS records, the back-channel address, the bindings), and with a domain deploys the apps of the
  contract once more, so `MAT_FRAME_ANCESTORS` names the new address (Compose recreates only what changed). Then it clears the mark.
- **Its client in MatIdentity.** An install that registered `mattiverse` keeps it (`system.json`: `identity.clientId`, `naming.identityClientId`); a new install is `matos`.
  The sign-in always uses the stored one (`SystemConfig.SelfClientId`).
- **The instance name.** A stored *Mattiverse* (the old default) becomes *MatOS*, once, with the upgrade; a name the person chose stays, and so does *Mattiverse*
  given again later.
- **The home screen.** The places of the windows (`localStorage`) and the open windows of a tab (`sessionStorage`) move from `mattiverse.os.*` to `matos.os.*` once
  (`js/os.js`). The browser keeps them per address, so this works only where the address stays: `http://<host>:8030` keeps them, but under a domain MatOS moves
  from `mattiverse.<domain>` to `matos.<domain>`, which cannot read what the old address kept: there the windows open in their default places once. Accepted.

Kept on purpose: the Data Protection application name `Mattiverse` (`Program.cs`) and the purpose of the secret protector `Mattiverse.Secrets.v1`
(`DataProtectionSecretProtector.Purpose`): both are part of the key derivation, another name would make every protected secret unreadable; the domain
`mattiverse.de`, the branches `mattiverse-integration` of the engines and the old name of the repository (`Real-TTX/Mattiverse`, renamed to `Real-TTX/MatOS` on 2026-11-26; GitHub forwards the old address). Not carried over: the cookie names (`matos.auth`): a person
signs in once more after the upgrade.

Decided (the owner, 2026-11-26): the older matOS desktop is retired. Its repository becomes `Real-TTX/MatOS-legacy` (archived) and its images move to
`ghcr.io/real-ttx/matos-legacy`; this app is `Real-TTX/MatOS` and publishes `ghcr.io/real-ttx/matos` (CI names it explicitly) and, for a while, the same
build as `ghcr.io/real-ttx/mattiverse` too (`LEGACY_IMAGE_NAME` in `build.yml`), so an install that still runs the old image gets MatOS with its next update.
The Docker names `matos` (project, container, volume, network) are this app's now; see [INTEGRATION.md](INTEGRATION.md).
