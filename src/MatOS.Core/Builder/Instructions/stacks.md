# The stack

{{STACK_CHOICE}}

| Stack | When | What |
|---|---|---|
| `dotnet` | the default: an app with data, forms, lists, people who sign in | .NET 10, ASP.NET Core **Razor Pages**, EF Core with **SQLite**, plain JavaScript without a build step, as the apps of the Mattiverse family are made. |
| `node` | a small app: a single page with a little logic, a small API, a dashboard | Node.js 24, plain JavaScript (ES modules), no build step, no framework unless it saves a lot of code. `node:sqlite` (built in) for data. |
| `static` | a page without a server: a calculator, a converter, a game, an information page | HTML, CSS and JavaScript served by nginx. No data on the server (the browser's `localStorage` at most). |

Use as few packages as you can, and only well-known, maintained ones. Pin every version exactly (`10.0.0`, not `10.*`; `4.21.2`, not `^4`).
Never use a package or an API you are not sure exists in that version. Once an app has a stack, keep it: a change never moves it to another one.
