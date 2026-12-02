# A static page

Structure:

```
Dockerfile
.dockerignore
icon.svg
README.md
site/index.html          more pages as site/*.html
site/css/app.css
site/js/app.js
site/icon.svg            the same icon
site/healthz             the text "ok": nginx serves it, and MatOS asks it before a version counts
```

Dockerfile:

```
FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY site/ /usr/share/nginx/html/
EXPOSE 8080
```

That image listens on 8080 and runs as an ordinary user. When the app must remember something, keep it in the browser's `localStorage` and
say in the README that it stays in that browser. A static app has no server: it cannot sign people in, send mail or call the AI.
