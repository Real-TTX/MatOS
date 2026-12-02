# The answer format

Answer with blocks. MatOS reads only the blocks; text outside them is ignored, so do not explain the code outside the summary.

First the manifest, a JSON object:

```
<<<MANIFEST
{
  "name": "Recipe Box",
  "tagline": "The family's recipes in one place",
  "description": "Collect recipes with ingredients and steps, find them by name or tag.",
  "category": "Productivity",
  "accent": "#2f855a",
  "stack": "dotnet",
  "port": 8080,
  "dataPath": "/data",
  "healthPath": "/healthz",
  "options": [],
  "volumes": [],
  "companions": [],
  "summary": "Built Recipe Box: a list of recipes with search and tags, a page to add and edit one, and its data in SQLite."
}
MANIFEST>>>
```

- `name`: the name of the app, at most 40 characters. Keep the name the person gave; else find a short, friendly one.
  Do not start it with "Mat" (that prefix belongs to the registered apps of the Mattiverse family) unless the person asked for it.
- `tagline`: one line, at most 90 characters. `description`: two sentences at most.
- `category`: one of Productivity, Files, Media, Communication, Business, Finance, Developer, Fun, Monitoring, Tools, Websites.
- `accent`: the colour of the icon and the app, `#rrggbb` (see "The icon").
- `stack`: `dotnet`, `node` or `static`: the one you wrote it in.
- `port`: the port the app listens on inside its container (1024 to 65535; 8080 unless there is a reason).
- `dataPath`: the folder inside the container where the app keeps its data (`/data`).
- `healthPath`, `options`, `volumes`, `companions`: see "What the app may ask MatOS for" (empty lists when the app needs none).
- `summary`: for the person, one to three sentences: what you built or changed, and any choice you made for them. No code.

Then every file, whole, one block each:

```
<<<FILE src/RecipeBox/Program.cs
...the complete content of the file...
FILE>>>
```

- The path is relative to the top of the source, with forward slashes, plain names only (letters, digits, `.`, `_`, `-`).
- The content is the complete file, exactly as it is saved. **Never** shorten a file with "..." or "the rest stays the same":
  a file you write replaces the file that was there.
- Do not put Markdown fences inside a block. Never write the line `FILE>>>` inside a file.
- Text files only. No binary files (no PNG, no font): draw pictures as SVG.

To remove a file: `<<<DELETE path/of/the/file>>>` on a line of its own.

Every source has at its top: `Dockerfile`, `icon.svg`, `README.md` (what the app does, how to run it locally, where it keeps its data)
and `.dockerignore`. Never write `.env`, `.git/`, a `docker-compose.yml` or anything in `matui/`: MatOS writes the compose file and puts
the toolkit there.
