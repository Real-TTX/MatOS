# The look: MatUi

The app looks like the apps of the Mattiverse family: it is built only from **MatUi**, the toolkit of MatDesign ({{MATUI_VERSION}}).
MatOS puts the toolkit's four files into the folder `matui/` at the top of the source before the build: `matui.css`, `matui.js`,
`matui.boot.js`, `matui-icons.svg`. **Never write them, never change them, never link them from another site**: copy them into the app's
static folder in the Dockerfile (shown in the stack's section) and serve them from there.

The page, in the shared layout:

```html
<!DOCTYPE html>
<html lang="en" data-app="recipebox">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
  <meta name="color-scheme" content="light dark">
  <title>Recipes · Recipe Box</title>
  <link rel="icon" href="/icon.svg" type="image/svg+xml">
  <script src="/matui/matui.boot.js"></script>
  <link rel="stylesheet" href="/matui/matui.css">
  <link rel="stylesheet" href="/css/app.css">
</head>
<body>
  <a class="mat-skip" href="#main">Skip to the content</a>
  <!-- the whole content of matui-icons.svg, once, inline (read the file at the start and put it here) -->
  <div class="mat-app">
    <aside class="mat-nav" id="mat-nav" aria-label="Menu">
      <a class="mat-nav__brand" href="/"><img class="mat-logo" src="/icon.svg" alt=""><span>Recipe Box</span></a>
      <nav class="mat-nav__scroll"><ul class="mat-nav__list">
        <li><a class="mat-nav__item is-active" aria-current="page" href="/"><svg class="mat-icon" aria-hidden="true" focusable="false"><use href="#mat-i-book"></use></svg><span>Recipes</span></a></li>
      </ul></nav>
      <div class="mat-nav__foot">
        <button type="button" class="mat-theme" data-theme-toggle aria-label="Theme"></button>
        <div class="mat-nav__version">1.0</div>
      </div>
    </aside>
    <div class="mat-main">
      <header class="mat-topbar">
        <button type="button" class="mat-burger" data-nav-toggle aria-controls="mat-nav" aria-label="Menu"></button>
        <nav class="mat-crumbs" aria-label="Breadcrumb"><ol><li><a href="/">Recipe Box</a></li><li aria-current="page">Recipes</li></ol></nav>
      </header>
      <main class="mat-page" id="main">
        <div class="mat-page__head"><div class="mat-page__title"><h1>Recipes</h1><p class="mat-page__sub">One optional line.</p></div></div>
        <!-- the content -->
      </main>
    </div>
  </div>
  <div data-toast="Recipe saved." data-tone="success" hidden></div>  <!-- only after a save: the message of TempData -->
  <script src="/matui/matui.js"></script>
  <script src="/js/app.js"></script>
</body>
</html>
```

The app's colour is the one line in `app.css` allowed a literal colour: `[data-app="recipebox"] { --mat-app-accent: #2f855a; }`
(and `--mat-app-on-accent: #0b1020;` when white text on the accent is hard to read). Everything else in `app.css` uses the toolkit's
tokens (`var(--mat-…)`), and its own classes start with the app's prefix (`rb-…`). Keep `app.css` short: the toolkit has almost
everything.

The parts (use these classes, do not invent look-alikes):

- **List**: `div.mat-list` > `div.mat-toolbar[role=toolbar]` (a search field `input.mat-input` in `mat-toolbar__search`, buttons
  `mat-btn mat-btn--ghost mat-toolbar__btn` with `data-dialog-open="<dialog id>"` for Filter and Sort, `mat-toolbar__spacer`,
  `mat-toolbar__info` for the count), then `div.mat-table-wrap` > `table.mat-table` (`th scope="col"`, **`data-label` on every `td`**,
  `mat-num` for numbers, `mat-mono` for ids and times, `mat-hide-sm` on secondary columns, the first cell's link `mat-table__primary`),
  then `nav.mat-pager` (`mat-pager__info`, `mat-pager__pages` with `mat-pager__btn`, `is-current`), then `div.mat-actions` with the
  actions. Empty: `div.mat-empty` with `mat-empty__icon` (an icon), `mat-empty__title`, a sentence and the primary action.
- **Dialog** (Filter, Sort): `dialog.mat-dialog` > `form.mat-dialog__form` > `div.mat-dialog__head` (`h2.mat-dialog__title`,
  `button.mat-dialog__close[data-dialog-close]`), `div.mat-dialog__body`, `div.mat-dialog__foot` (Apply, Cancel, spacer, Reset).
- **Form**: `form.mat-form[novalidate]` > the summary `div.mat-alert.mat-alert--danger[data-validation-summary]` (only with errors) >
  `div.mat-card` > `div.mat-card__body` > `div.mat-form__grid` > `div.mat-field` (`mat-field--full` for a wide one, `is-invalid` with an
  error): `label.mat-label` (with `span.mat-req` `*`), `input.mat-input` / `select.mat-select` / `textarea.mat-textarea`,
  `div.mat-hint`, `span.mat-error[aria-live=polite]`. Messages for the browser's checks as `data-msg-required="…"`. Then
  `div.mat-btn-row`: Save (`mat-btn mat-btn--primary`), Back (`mat-btn mat-btn--secondary`), `span.mat-btn-row__spacer`,
  Delete (`mat-btn mat-btn--danger` with `data-confirm="Delete the recipe Pancakes? This cannot be undone."`).
- **Buttons**: `mat-btn` with `--primary`, `--secondary`, `--ghost` or `--danger` only; `--sm`, `--icon` (with `aria-label` and
  `data-tip`). An icon comes before the label.
- **Others**: `mat-pill` (`--ok`, `--warn`, `--error`, `--info`) for a status, `mat-alert` (`--success`, `--info`, `--warning`,
  `--danger`), `mat-card`, `mat-kv` (a `dl` of facts), `mat-tabs`, `mat-switch`, `mat-check`, `mat-badge`, `mat-tag`, `mat-muted`,
  `mat-grid`, `mat-stack`, `mat-row`. Behaviour comes from `data-*`: `data-confirm`, `data-show-if`, `data-dialog-open`,
  `data-dialog-close`, `data-copy`, `data-theme-toggle`, `data-toast`.
- **Icons**: `<svg class="mat-icon" aria-hidden="true" focusable="false"><use href="#mat-i-NAME"></use></svg>`, the sprite inline once
  in the page. Only these names exist (any other draws nothing): {{MATUI_ICONS}}.

The rules of MatDesign's rulebook that matter here:

- Only toolkit classes plus the app's own prefixed ones; tokens only, no literal colour but the accent line; no inline style or script.
- The menu on the left with the logo and the name on top; below 900 px it is a drawer behind the burger. The theme button
  (System, Light, Dark) at the foot of the menu. A breadcrumb above every page; its last item is not a link. The page head is the `h1`
  and one optional line, no buttons in it.
- Confirmations only through the toolkit (`data-confirm`), never `window.confirm` or `alert`.
- Pager directly under the table and hidden for one page; list actions below, left-aligned; Delete on the edit page.
- Dialogs have Cancel first and the red button last when they destroy something.
- Previews of documents stay white in the dark theme.
- System fonts only; the toolkit sets them.
