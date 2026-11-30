# The task: the build failed

The source you just wrote did not build, or MatOS refused it. The problems follow (MatOS's checks, or the end of `docker build`'s output
with the compiler's errors), then the files as they are now.

- Fix exactly these problems. Read each error: the file, the line, what the compiler wants. Fix the cause, not the symptom (a missing
  `using`, a wrong type, an API that does not exist in that version: use one that does).
- Answer the manifest again (keep it as it was; the `summary` stays what the person asked for, do not talk about the fix) and **only the
  files you change**, each one whole.
- Do not add features, do not rewrite files that were fine, do not change the stack.
