# The task: fix what failed

The source you just wrote did not work. The problems follow: MatOS's checks of the source, the end of `docker build`'s output with the
compiler's errors, or what happened when MatOS started the image (the app stopped, did not answer its health path, or `/` answered with
an error) with the app's log. Then the files as they are now.

- Fix exactly these problems. Read each error: the file, the line, what the compiler or the log says. Fix the cause, not the symptom (a
  missing `using`, a wrong type, an API that does not exist in that version: use one that does; a folder the app cannot write: create it
  in the Dockerfile and give it to the app's user; a variable that is not set: start without it).
- Answer the manifest again (keep it as it was; the `summary` stays what the person asked for, do not talk about the fix) and **only the
  files you change**, each one whole.
- Do not add features, do not rewrite files that were fine, do not change the stack.
