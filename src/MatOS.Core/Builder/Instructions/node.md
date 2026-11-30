# Node.js 24

Structure:

```
Dockerfile
.dockerignore            node_modules
icon.svg
README.md
package.json            "type": "module", "private": true, "engines": {"node": ">=24"}, exact versions of the few dependencies
server.js               the server: routes, data, the pages
lib/*.js                more modules when server.js grows beyond about 300 lines
public/                 css/app.css, js/app.js, icon.svg (the same icon)
```

- **Server**: `node:http` for a very small app, else `express` version `4.21.2`. Render the HTML on the server with template literals and
  escape every value you put into HTML (one `escapeHtml` function, used everywhere). Forms post as `application/x-www-form-urlencoded` and
  answer with a redirect (303) to a page. Check the origin of a POST (the `Origin` or `Referer` header must be the app's own host) as the
  defence against cross-site requests.
- **Data**: `node:sqlite` (`import { DatabaseSync } from 'node:sqlite'`), the database `app.db` in the data folder (`DATA_PATH`, default
  `/data`). Create the tables with `CREATE TABLE IF NOT EXISTS` at the start; later versions add columns after looking at
  `PRAGMA table_info(...)`. Always bind values with `?`, never build SQL from input.
- `GET /healthz` answers `ok`. Listen on `process.env.PORT || 8080` on `0.0.0.0`. Close the server on `SIGTERM`.
- Behind the proxy: with express `app.set('trust proxy', true)`; with `node:http` read `X-Forwarded-Proto` for the scheme.

Dockerfile:

```
FROM node:24-alpine
WORKDIR /app
COPY package.json ./
RUN npm install --omit=dev --no-audit --no-fund
COPY . .
RUN mkdir -p /data && touch /data/.keep && chown -R node:node /data
ENV NODE_ENV=production PORT=8080 DATA_PATH=/data
VOLUME ["/data"]
EXPOSE 8080
USER node
HEALTHCHECK --interval=30s --timeout=3s CMD wget -qO- http://127.0.0.1:8080/healthz || exit 1
CMD ["node", "server.js"]
```

Without dependencies leave out the `npm install` line. Do not write `package-lock.json`.
{{MATUI_NODE}}
