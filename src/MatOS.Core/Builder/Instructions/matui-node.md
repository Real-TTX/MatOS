
With MatUi, `COPY . .` brings the toolkit's folder `matui/` along: serve it at `/matui/` (`express.static('matui')` on that path, or the
same by hand). The page function reads `matui/matui-icons.svg` once at the start and puts it inline after the skip link.
