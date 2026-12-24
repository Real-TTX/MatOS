// The browser that draws the wallpapers. Never Edge or Chrome on Windows: Playwright gives every launch a fresh profile, and each such start
// counts as a failed Windows sign-in (ten lock the account). There Playwright's own headless shell
// (npx playwright-core install chromium-headless-shell); elsewhere (CI on Linux) the channel stays as it was.
const fs = require('fs');
const path = require('path');
const { chromium } = require(path.join(__dirname, '..', '..', 'tests', 'e2e', 'node_modules', 'playwright-core'));

function target(channel) {
  if (process.platform !== 'win32') { return channel ? { channel } : {}; }
  const custom = process.env.PLAYWRIGHT_BROWSERS_PATH;
  const root = custom && custom !== '0' ? custom : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) { return { executablePath: exe }; }
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}

module.exports = { launch: (args = []) => chromium.launch({ ...target('msedge'), headless: true, args }) };
