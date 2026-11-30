# The platform contract (/api, the home screen of MatOS)

The app describes itself to MatOS through the platform contract of MatDesign (contract 2), so MatOS shows its launcher, a quick action and a
widget on its home screen, and a page *Manage* with its state. MatOS gives it `MAT_API_KEY`, `MAT_INTERNAL_URL` and, when it has one,
`MAT_PUBLIC_URL`.

The app serves, as JSON in camelCase:

- **`GET /api`** (anonymous): what the app is and offers. It never holds a value, a person or a secret, only the description. Example:

```json
{ "contract": 2,
  "app": { "id": "recipebox", "name": "Recipe Box", "description": "The family's recipes", "version": "1.0.0", "icon": "/icon.svg", "accent": "#2f855a", "home": "/" },
  "auth": { "apiKey": true },
  "pages": [ { "id": "overview", "label": "Overview", "icon": "dashboard", "sections": [ { "kind": "tiles", "items": ["recipes"] } ] } ],
  "state": [ { "key": "recipes", "label": "Recipes", "widget": "number", "icon": "book" } ],
  "configure": [],
  "actions": [],
  "consumes": [],
  "contributes": {
    "launchers": [ { "id": "main", "label": "Recipe Box", "icon": "/icon.svg", "url": "/" } ],
    "quickActions": [ { "launcher": "main", "label": "New recipe", "icon": "plus", "url": "/recipes/new" } ],
    "widgets": [ { "id": "count", "label": "Recipes", "kind": "stat", "size": "small", "items": ["recipes"], "url": "/", "refresh": 300 } ] } }
```

- **`GET /api/health`** (anonymous, fast): `{"status": "ok", "app": "recipebox", "version": "1.0.0", "time": "<ISO 8601>", "checks": []}`;
  `503` with `"down"` only when the app cannot work (its database fails).
- **`GET /api/state`** (with the key): `{"time": "<ISO 8601>", "values": {"recipes": {"value": 12}}}`: the values of every key of `state`.
- **`GET /api/connections`** (with the key): `{"uses": [], "offers": [], "contributes": {}}`.

Rules:

- The key: the header `X-Api-Key` compared in constant time with `MAT_API_KEY` (`CryptographicOperations.FixedTimeEquals`,
  `crypto.timingSafeEqual`). Without `MAT_API_KEY` every call that needs the key answers `401`. Wrong or missing key: `401`.
- Every key named in a page section or a widget exists in `state`. `widget` is one of `number`, `text`, `bool`, `time`, `meter`, `status`;
  a widget's `kind` one of `stat`, `meter`, `tiles`, `list`; its `size` `small`, `medium` or `wide`; `refresh` at least 30.
- Icons are names of MatUi's sprite (`plus`, `book`, `list`, `dashboard`, ...); `app.icon` and the URLs are paths of the app.
- `app.id` is the app's slug: `{{SLUG}}`. The description is static per version: values only in `/api/state`.
- These endpoints are outside the sign-in (they have their own key) and outside the anti-forgery check.
