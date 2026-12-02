# How MatOS runs the app

You write the Dockerfile; MatOS writes everything else. It builds the image from the source (`docker build` at the top of the source,
nothing else is in the build) and runs one container from it:

- **One service, one container.** No second container of your own: SQLite and files in the data folder are enough. Only the companions
  MatOS offers (PostgreSQL, Redis; see "What the app may ask MatOS for") may run beside it, and only when they are needed.
- **The port** of the manifest is reached by MatOS's reverse proxy on Docker's network. Do not publish it, do not use 80 or 443, do not
  expect https inside the container. The app is opened at its own host name (`https://recipes.example.com/`), at the root path: links
  and assets are relative to `/`.
- **The data folder** of the manifest (`/data`) is a volume: everything the app keeps goes there, and nothing else survives an update.
  The Dockerfile creates it and gives it to the app's user. Folders below it are created by the app when it needs them.
- **`/source`** is the app's own source, mounted read-only (it is how MatOS backs it up with the data). The app never uses it.
- **Environment**: `TZ` (the time zone of the server), `DATA_PATH` if the Dockerfile sets it, `MAT_FRAME_ANCESTORS` (see "Security"),
  the app's options, its companions, and the variables of what the person switched on (below). Each of them may be empty or missing:
  the app starts without them, and a feature that needs one says in its page that it is not set up, instead of failing.
- **Start**: the app is ready within a few seconds and creates what it needs (the database, the folders) itself. It never asks a question
  on the terminal and needs no setup step by hand. It answers `GET` on its health path (`/healthz`) with `ok`. MatOS tries every new
  version this way before it counts (see "What the app may ask MatOS for").
- **The Dockerfile** asks for nothing but a build: no `--privileged`, no `security=insecure`, no `network=host`, no Docker socket, nothing
  copied from outside the source. MatOS refuses such a Dockerfile.
- The source is built for this one server. No CI files, no Helm charts, no compose file.
