# Notifications through MatOS (notify)

The app tells the people of this server about what happened (a reminder, something that failed, something that needs them) through
**MatOS's notifications**: the bell of MatOS, its push messages and its mail. MatOS gives it:

| Variable | What |
|---|---|
| `MATOS_NOTIFY_URL` | where to post: `POST {MATOS_NOTIFY_URL}` |
| `MATOS_NOTIFY_TOKEN` | `Authorization: Bearer <MATOS_NOTIFY_TOKEN>` |

- The body: `{"title": "…" (required, at most 200), "text": "…" (at most 2000), "severity": "info" | "success" | "warning" | "error",
  "link": "https://…" (optional, the thing in the app), "key": "…" (optional: the same key again updates the same notification instead of
  a new one), "audience": "admins" | "everyone"}`. MatOS answers `202`; `429` when more than 30 come in a minute.
- `POST {MATOS_NOTIFY_URL}/resolve` with `{"key": "…"}` closes a notification that is no longer true.
- Without the variables the app does nothing of this. A notification that cannot be sent never stops the app.
- Notify only what a person wants to know; never one per page view or per small change.
