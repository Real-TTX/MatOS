#!/usr/bin/env node
// Draws the icon of the Windows installer from the planet logo (src/MatOS.Web/wwwroot/img/logo.svg, kept as it is): src/MatOS.Installer/Assets/matos.ico (16 to 256 px, PNG
// in the ICO: the icon of the exe, of the Start menu entry and of Installed apps) and Assets/logo-256.png (the header of the setup window). Run it again when the logo changes:
//   cd tests/e2e && npm install && cd ../.. && node scripts/installer-icon.js
// It renders with Playwright's headless shell through playwright-core of tests/e2e (no other tool).
const fs = require('fs');
const path = require('path');
const { chromium } = require(path.join(__dirname, '..', 'tests', 'e2e', 'node_modules', 'playwright-core'));

const root = path.join(__dirname, '..');
const svg = fs.readFileSync(path.join(root, 'src', 'MatOS.Web', 'wwwroot', 'img', 'logo.svg'), 'utf8');
const assets = path.join(root, 'src', 'MatOS.Installer', 'Assets');
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

(async () => {
  const browser = await chromium.launch({ ...__launchTarget('msedge') });
  const page = await browser.newPage();
  const pngs = [];
  for (const size of sizes) {
    await page.setViewportSize({ width: size, height: size });
    await page.setContent(`<html><body style="margin:0;background:transparent">${svg.replace('<svg ', `<svg width="${size}" height="${size}" `)}</body></html>`);
    pngs.push(await page.screenshot({ omitBackground: true, clip: { x: 0, y: 0, width: size, height: size } }));
  }
  await browser.close();

  // ICO: a header, one entry of 16 bytes per size, then the PNGs (Windows Vista and newer read PNG in an ICO)
  const header = Buffer.alloc(6);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(sizes.length, 4);
  const entries = [];
  let offset = 6 + 16 * sizes.length;
  sizes.forEach((size, i) => {
    const entry = Buffer.alloc(16);
    entry.writeUInt8(size >= 256 ? 0 : size, 0);
    entry.writeUInt8(size >= 256 ? 0 : size, 1);
    entry.writeUInt8(0, 2);
    entry.writeUInt8(0, 3);
    entry.writeUInt16LE(1, 4);
    entry.writeUInt16LE(32, 6);
    entry.writeUInt32LE(pngs[i].length, 8);
    entry.writeUInt32LE(offset, 12);
    offset += pngs[i].length;
    entries.push(entry);
  });
  fs.mkdirSync(assets, { recursive: true });
  fs.writeFileSync(path.join(assets, 'matos.ico'), Buffer.concat([header, ...entries, ...pngs]));
  fs.writeFileSync(path.join(assets, 'logo-256.png'), pngs[sizes.indexOf(256)]);
  console.log(`wrote ${path.join(assets, 'matos.ico')} (${sizes.join(', ')} px) and logo-256.png`);
})().catch(error => { console.error(error); process.exit(1); });

// Never Edge or Chrome on Windows: Playwright gives every launch a fresh profile, and each such start
// counts as a failed Windows sign-in (ten lock the account). There Playwright's own headless shell
// (npx playwright-core install chromium-headless-shell); elsewhere (CI on Linux) the channel stays as it was.
function __launchTarget(channel) {
  if (process.platform !== 'win32') return channel ? { channel } : {};
  const fs = process.getBuiltinModule('fs'), path = process.getBuiltinModule('path');
  const custom = process.env.PLAYWRIGHT_BROWSERS_PATH;
  const root = custom && custom !== '0' ? custom : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}
