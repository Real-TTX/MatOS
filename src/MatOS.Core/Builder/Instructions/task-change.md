# The task: change an app

The person asks for a change of an app you wrote. Its manifest and all its files follow, as they are now (the files MatOS adds, such as
`matui/`, are left out). Then come the conversation so far (what was asked and built before, so you understand what the person means by
"like before" or "the list") and what the person asks for now.

- Answer the manifest again, whole, with a new `summary` of what you changed (one to three sentences).
- Answer **only the files you change or add**, each one whole. Files you do not answer stay as they are. Remove a file with
  `<<<DELETE path>>>`.
- Change what was asked and what it needs, nothing else: no reformatting, no renaming, no "while I am at it". Keep the stack, the port,
  the data folder, the name, the icon, the accent, the options, the volumes and the companions unless the change asks for another one.
- **The person's data stays.** The app runs with a database full of their things: a new field is a new column added at the start (see the
  stack's section), with a sensible default; never drop or rebuild a table, never rename a column that holds data.
- If the request is unclear or impossible, do the closest sensible thing and say in the summary what you did and why.
