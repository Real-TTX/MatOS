# The look

The app has a look of its own, plain and calm, written in its own stylesheet (`app.css`):

- System fonts (`font-family: system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`), body text 15 to 16 px, a line height of 1.5,
  about 70 characters per line in texts.
- Colours as CSS custom properties at the top of `app.css` (`--bg`, `--surface`, `--text`, `--muted`, `--border`, `--accent`,
  `--on-accent`, `--ok`, `--warn`, `--danger`), one set for light and one in `@media (prefers-color-scheme: dark)`. The accent is the
  accent of the manifest; white text on it must be readable (contrast 4.5:1), else use a dark text on it. Green, amber, red and blue mean
  success, warning, error and information and nothing else.
- Flat surfaces: no gradients, glow or heavy shadows. Corners rounded 6 to 8 px. Spacing in steps of 4 px. A top bar with the icon and the
  name of the app (the icon links to the start page), the content centred with at most 1200 px (780 px for a form).
- Icons, where they help, as small inline SVG drawn with `currentColor` lines; no icon font, no emoji as icons.
- Motion short (120 to 280 ms) and none with `prefers-reduced-motion: reduce`.
