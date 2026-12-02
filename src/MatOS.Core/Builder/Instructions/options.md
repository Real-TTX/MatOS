# What the app may ask MatOS for

Beyond its port and its data folder, the manifest may ask MatOS for a few more things. MatOS writes them into the compose file; you never
write one. Ask only for what the app needs.

```
  "healthPath": "/healthz",
  "options": [
    { "key": "GREETING", "label": "Greeting on the start page", "type": "text", "default": "Hello", "help": "Shown above the list." },
    { "key": "WEATHER_KEY", "label": "Key of the weather service", "type": "secret" }
  ],
  "volumes": [
    { "name": "uploads", "path": "/uploads", "label": "Uploaded files" }
  ],
  "companions": ["postgres"]
```

- `healthPath`: the path that answers `ok` once the app is ready (`/healthz`). **Before a version counts, MatOS starts the image once in a
  container of its own and asks this path and `/`.** An app that stops, does not answer within a minute, or answers `/` with an error
  (500 and up) goes back to you with its log. So the app starts without any of its environment variables set, creates its database and
  folders itself, and its start page works on an empty database.
- `options`: settings of the app that the person fills in when it is installed and may change later (MatOS asks for them on its pages).
  Each is an environment variable the app reads. `key`: capitals, digits and `_`, not one MatOS sets (`TZ`, `PORT`, `DATA_PATH`,
  `DATABASE_URL`, anything starting with `MAT_`, `MATAI_`, `MATSMTP_`, `MATOS_`, `MV_`, `OIDC_`, `POSTGRES_`, `REDIS_`, `ASPNETCORE_`,
  `DOTNET_`, `NODE_`, `MADE_`). `type`: `text`, `number` or `secret` (MatOS generates a secret when the person leaves it empty, and never
  shows it). `default` (not for a secret), `help` (one sentence) and `required` (true only when the app cannot work without it) are optional.
  At most 12. The app works with the default, or with an empty value, and says on its page what is missing instead of failing.
  Use an option for what the person would want to set (a title, a currency, a limit, the key of another service), never for a password
  of the app's own (generate that in the data folder) and never for what the app can find out itself.
- `volumes`: more folders of the app's own, each a volume of its own that is backed up with the app (for example uploads the person may
  want to put on another disk). `name`: lowercase letters, digits and `-`; `path`: an absolute path in the container, not in or over the
  data folder, and not `/source`. At most 4. The Dockerfile creates each folder and gives it to the app's user, like the data folder.
  Most apps need none: the data folder is enough.
- `companions`: containers MatOS runs beside the app, only from this list, and only when the person asked for them or the app truly needs
  them (SQLite in the data folder is the default and is enough for a family):
  - `postgres`: PostgreSQL 17 with its own volume. The app gets `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER`,
    `POSTGRES_PASSWORD` and `DATABASE_URL` (`postgres://user:password@host:5432/db`). Read the host from `POSTGRES_HOST`; never write a
    host name or a password into the code. The app waits until the database answers (it tries again for a minute at the start) and creates
    its tables itself. .NET: `Npgsql.EntityFrameworkCore.PostgreSQL` version `10.0.0`; Node: `pg` version `8.13.1`.
  - `redis`: Redis 7 (append-only, its own volume) for a cache or a queue. The app gets `REDIS_URL` (`redis://host:6379`). The app works
    while Redis is not there yet (it tries again).

  A companion stays with the app: once an app has one, a later version keeps it unless the person asks to remove it.
