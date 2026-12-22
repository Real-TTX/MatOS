// The pictures of the README (docs/images) from a throwaway MatOS with a real Docker engine: scripts/readme-shots.sh sets it up (a docker:dind on a
// Docker host, MatOS in there, the ports tunnelled to 127.0.0.1) and runs this file phase by phase:
//   node readme-shots.js setup   the first start: Welcome, the account, the engines, the way to the apps, the progress, MatIdentity, the mail, Getting started
//   node readme-shots.js demo    the demo data through the UI: apps from the store, a backup target, a plan, a backup
//   node readme-shots.js shots   every other picture
// The browser is Playwright's headless shell (never Edge or Chrome on Windows), started with --lang=en-GB and a fixed clock, 1360 x 900 at 2x (a phone 390 x 844).
// MatOS is reached as http://homeserver.local:8030 (MATOS_HOST, mapped to 127.0.0.1 by the resolver of the browser, the address the first start gives the apps).
// The account is the test account admin@example.com / Start12345 with the name Anna. Pictures go to docs/images (MATOS_SHOTS_DIR for another folder);
// MATOS_SHOTS_ONLY=name,name takes only those.
const { chromium } = require('playwright-core');
const fs = require('fs');
const path = require('path');

const PHASE = process.argv[2] || 'shots';
const HOST = process.env.MATOS_HOST || 'homeserver.local';
const BASE = `http://${HOST}:8030`;
const USER = { name: 'Anna', email: 'admin@example.com', password: 'Start12345' };
const OUT = path.resolve(process.env.MATOS_SHOTS_DIR || path.join(__dirname, '..', '..', 'docs', 'images'));
const ONLY = (process.env.MATOS_SHOTS_ONLY || '').split(',').map(s => s.trim()).filter(Boolean);
const STATE = path.join(__dirname, '.readme-shots-state.json');
// Saturday morning, the time of the pictures
const CLOCK = new Date(process.env.MATOS_SHOTS_TIME || '2026-12-12T10:24:00');
const DESKTOP = { viewport: { width: 1360, height: 900 }, deviceScaleFactor: 2, colorScheme: 'dark' };
const PHONE = { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true, colorScheme: 'dark' };

const sleep = ms => new Promise(r => setTimeout(r, ms));
const wanted = name => !ONLY.length || ONLY.includes(name);

async function launch() {
  return chromium.launch({ ...launchTarget(), headless: true, args: ['--lang=en-GB', `--host-resolver-rules=MAP ${HOST} 127.0.0.1`] });
}

async function newPage(browser, options = DESKTOP, signedIn = true) {
  const ctx = await browser.newContext({ ...options, locale: 'en-GB', timezoneId: 'Europe/Berlin', ...(signedIn && fs.existsSync(STATE) ? { storageState: STATE } : {}) });
  const page = await ctx.newPage();
  page.setDefaultTimeout(60000);
  await page.clock.setFixedTime(CLOCK);
  page.on('pageerror', e => console.log('  page error: ' + e.message));
  return page;
}

async function settle(page, ms = 600) {
  await page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
  await Promise.race([page.evaluate(() => document.fonts && document.fonts.ready).catch(() => {}), sleep(5000)]);
  await sleep(ms);
}

async function shot(page, name, options = {}) {
  if (!wanted(name)) { return; }
  console.log('  ... ' + name + ' at ' + page.url());
  await settle(page, options.wait || 600);
  await page.screenshot({ path: path.join(OUT, name + '.png'), fullPage: !!options.full, caret: 'initial', animations: 'disabled' });
  console.log('  ' + name + '.png');
}

async function signIn(browser) {
  const page = await newPage(browser, DESKTOP, false);
  await page.goto(BASE + '/');
  if (/\/Account\/Login|\/login|signin/i.test(page.url()) || await page.locator('input[type=password]').count()) {
    await page.fill('input[type=email], input[name*=Email], input[name*=mail], #Input_Email', USER.email).catch(() => {});
    await page.fill('input[type=password]', USER.password);
    await Promise.all([page.waitForLoadState('load'), page.locator('button[type=submit]').first().click()]);
    // MatIdentity's sign-in in MatOS's look: e-mail first, then the password
    if (await page.locator('input[type=password]').count()) {
      await page.fill('input[type=password]', USER.password);
      await Promise.all([page.waitForLoadState('load'), page.locator('button[type=submit]').first().click()]);
    }
    await page.waitForURL(u => new URL(u).host === `${HOST}:8030` && !/login/i.test(u.toString()), { timeout: 30000 });
  }
  await page.context().storageState({ path: STATE });
  await page.context().close();
}

// The first start: one picture per screen, the account of the pictures, the way "Only at home" with this computer as homeserver.local.
// It goes on where the first start stands (signed in again with the local password when the browser was closed in between).
async function setup(browser) {
  const page = await newPage(browser, DESKTOP, false);
  const at = p => new URL(page.url()).pathname.toLowerCase() === p.toLowerCase();
  await page.goto(BASE + '/Setup');
  if (/\/Account\/Login/i.test(page.url())) {
    await page.fill('#Input_Username', USER.email);
    await page.fill('#Input_Password', USER.password);
    await Promise.all([page.waitForURL(u => !/Login/i.test(u.toString())), page.click('button[type=submit]')]);
    await page.goto(BASE + '/Setup');
  }
  console.log('  first start at ' + page.url());
  if (at('/Setup')) {
    await shot(page, 'setup-welcome', { wait: 1200 });
    await page.click('.ob-step.is-active [data-ob-next]');
    await page.fill('#Input_Name', USER.name);
    await page.fill('#Input_Email', USER.email);
    await page.fill('#Input_Password', USER.password);
    await page.fill('#Input_ConfirmPassword', USER.password);
    await page.locator('#Input_Name').focus();
    await shot(page, 'setup-account');
    await Promise.all([page.waitForURL(/\/Setup\/Engines/), page.click('.ob-step.is-active button[type=submit]')]);
  }
  if (at('/Setup/Engines')) {
    await shot(page, 'setup-engines', { full: true });
    await Promise.all([page.waitForURL(/\/Setup\/Choose/), page.click('.ob-step.is-active button[type=submit]')]);
  }
  if (at('/Setup/Choose')) {
    await shot(page, 'setup-choose');
    await page.locator('label.ob-choice', { has: page.locator('input[value=home]') }).click();
    await page.click('.ob-step.is-active [data-ob-next]');
    await page.click('.ob-step.is-active [data-ob-next]');
    await page.waitForFunction(() => document.querySelectorAll('[data-ob-test-row][data-state=running], [data-ob-test-row][data-state=waiting]').length === 0, null, { timeout: 60000 }).catch(() => {});
    await Promise.all([page.waitForURL(/\/Setup\/Progress/, { timeout: 60000 }), page.click('.ob-step.is-active [data-ob-go]')]);
    await sleep(4000);
    await shot(page, 'setup-progress');
  }
  if (at('/Setup/Progress') || process.env.MATOS_SHOTS_PROGRESS === '1') {
    if (!at('/Setup/Progress')) { await page.goto(BASE + '/Setup/Progress'); }
    // every line done (the engines take a few minutes); asked by the page, whose resolver knows the host
    let retried = false;
    for (let i = 0; i < 240; i++) {
      const p = await page.evaluate(() => fetch('/api/setup/progress').then(r => r.json())).catch(() => null);
      if (p && p.anyFailed) {
        // once: Try all again (a line that waited for something slow)
        if (retried) { console.log('  a line failed: ' + JSON.stringify(p.steps.filter(s => s.error))); break; }
        retried = true;
        await page.reload();
        await Promise.all([page.waitForLoadState('load'), page.click('button:has-text("Try all again")')]);
        await sleep(5000);
        continue;
      }
      if (p && p.finished) { break; }
      if (i % 12 === 0 && p) { console.log('  ' + p.percent + ' % ' + (p.headline || '')); }
      await sleep(5000);
    }
    await page.reload();
    await page.evaluate(() => window.scrollTo(0, 0));
    await shot(page, 'setup-progress-done', { wait: 2000 });
    await Promise.all([page.waitForLoadState('load'), page.click('[data-ob-next-screen]')]);
  }
  if (at('/Setup/Account')) {
    await shot(page, 'setup-signin', { wait: 1500 });
    await Promise.all([page.waitForLoadState('load'), page.click('[data-ob-next-screen]')]);
  }
  if (at('/Setup/Mail')) {
    await page.fill('#AdminEmail', USER.email).catch(() => {});
    await shot(page, 'setup-mail', { wait: 1500 });
    await Promise.all([page.waitForLoadState('load'), page.click('button[type=submit]:has-text("Finish")')]);
  }
  await sleep(3000);
  console.log('  now at ' + page.url());
  await page.context().storageState({ path: STATE });
  await page.context().close();
}

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const browser = await launch();
  try {
    if (PHASE === 'setup') { await setup(browser); }
    else if (PHASE === 'signin') { await signIn(browser); }
    else if (PHASE === 'demo') { await require('./readme-shots-scenes').demo({ browser, newPage, shot, settle, sleep, BASE, DESKTOP, PHONE, USER }); }
    else { await require('./readme-shots-scenes').shots({ browser, newPage, shot, settle, sleep, BASE, DESKTOP, PHONE, USER, wanted }); }
  } finally {
    await browser.close();
  }
})().catch(e => { console.error(e); process.exit(1); });

function launchTarget() {
  if (process.platform !== 'win32') return {};
  const root = process.env.PLAYWRIGHT_BROWSERS_PATH && process.env.PLAYWRIGHT_BROWSERS_PATH !== '0'
    ? process.env.PLAYWRIGHT_BROWSERS_PATH : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}
