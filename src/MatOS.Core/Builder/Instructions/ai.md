# AI through MatAi (ai.openai)

Where the app uses AI (a summary, a suggestion, a translation, a chat), it asks **MatAi**, the AI gateway of this server, never a provider
of a model directly. MatOS gives it:

| Variable | What |
|---|---|
| `MATAI_URL` | the OpenAI-compatible API on Docker's network, ending in `/v1` |
| `MATAI_KEY` | the app's key: `Authorization: Bearer <MATAI_KEY>` |
| `MATAI_MODEL` | the model to ask for (a name MatAi knows, such as `default`) |

- Call `POST {MATAI_URL}/chat/completions` with `{"model": MATAI_MODEL, "messages": [...]}` (OpenAI's chat completions). Use plain HTTP
  (`HttpClient` in .NET, `fetch` in Node), no SDK of a provider. Stream (`"stream": true`, server-sent events) when the answer is long and
  the person waits for it; else a timeout of 120 seconds.
- Without `MATAI_URL` the AI features are not shown (or say "AI is not set up"); the rest of the app works.
- Errors come in OpenAI's shape (`{"error": {"message", "code"}}`): show a short message. `503` with `model_not_configured` means MatAi
  has no model yet, `429` means a limit was reached: say "try again later". Never retry in a loop.
- Do not ask for JSON mode or tools unless the feature needs them; ask for plain text and keep the prompt short and clear. Never send
  more of the person's data than the feature needs, and never a password or a key.
- The calls run on the server (the key never reaches the browser). A page that waits for the AI shows that it is working.
