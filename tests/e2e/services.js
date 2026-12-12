// Browser checks of MatOS Services (src/MatOS.Services), the Mattiverse Cloud: every page of the admin area, the portal and the public pages, light, dark
// and on a phone, in a real browser (Playwright's headless shell).
//   cd tests/e2e && npm install && node services.js            starts a local `dotnet run` of the service itself (service-run.js: Development, a data
//                                                              folder of its own, free ports, its mails as files in <data>/mail) and stops it at the end
//   node services.js http://127.0.0.1:5080                     against a service that runs already (in Development: the admin area and the portal answer
//                                                              on the machine itself, and the test account admin@example.com / Start12345 exists);
//                                                              MATOS_SERVICES_MAIL=<folder> names its mail folder, else the sign-up is not checked
// It signs in to the admin area with the test account of every Mat app (MATOS_USER / MATOS_PASSWORD for another one). In the portal it creates a
// Mattiverse account (the sign-up, the link of its mail, the sign-in), links a MatOS through the device flow (the API, the page of the code), gets a free
// address for it and one for a router (the live check, the key once, Manage on the DynDNS page), turns the second step on (a code computed here) and
// off, and deletes the account at the end, which gives its names back. Exit code 1 when a check fails.
const { chromium } = require('playwright-core');
const { startService, mailFor, totp } = require('./service-run');

const GIVEN = process.argv.slice(2).find(a => !a.startsWith('--'));
const USER = process.env.MATOS_USER || 'admin@example.com';
const PASSWORD = process.env.MATOS_PASSWORD || 'Start12345';
const ACCOUNT = `e2e-${Date.now().toString(36)}@example.com`;
const ACCOUNT_PASSWORD = 'a long password of the browser checks';
const results = [];
const errors = [];

async function check(name, fn) {
  try {
    await fn();
    results.push({ name, ok: true });
    console.log('  ok    ' + name);
  } catch (e) {
    results.push({ name, ok: false, why: e.message });
    console.log('  FAIL  ' + name + '\n        ' + e.message.split('\n')[0]);
  }
}

function expectTrue(value, what) {
  if (!value) { throw new Error(what); }
}

function expectEqual(actual, expected, what) {
  if (JSON.stringify(actual) !== JSON.stringify(expected)) {
    throw new Error(`${what}: expected ${JSON.stringify(expected)}, got ${JSON.stringify(actual)}`);
  }
}

const adminPages = name => [
  '/admin', '/admin?period=7d', '/admin/Accounts', '/admin/Installations', `/admin/Installations?q=${name}`, `/admin/Installations/Details?name=${name}`,
  '/admin/Tunnels', '/admin/Domains', '/admin/Statistics', '/admin/Statistics?period=12m', '/admin/Users', '/admin/Users/Edit', '/admin/Mail', '/admin/Settings',
  '/admin/Account', '/admin/Account?tab=password',
];
const portalPages = ['/account', '/account/addresses', '/account/address', '/account/settings', '/account/settings?tab=password',
  '/account/settings?tab=security', '/account/settings?tab=delete', '/account/link', '/account/secondstep'];
const publicPages = ['/', '/dyndns', '/dyndns/rules', '/dyndns/manage', '/account/signin', '/account/signup', '/account/forgot'];

(async () => {
  const service = GIVEN
    ? { base: GIVEN.replace(/\/$/, ''), stop: async () => {}, mail: process.env.MATOS_SERVICES_MAIL || null }
    : await startService();
  const BASE = service.base;
  console.log('MatOS Services at ' + BASE);
  const browser = await chromium.launch({ ...__launchTarget('msedge'), headless: true }).catch(() => chromium.launch({ ...__launchTarget('chrome'), headless: true }));

  async function context(options, signIn) {
    const ctx = await browser.newContext(options);
    const page = await ctx.newPage();
    page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
    page.on('console', m => { if (m.type() === 'error') { errors.push(page.url() + ': ' + m.text()); } });
    if (signIn === 'admin') {
      await page.goto(BASE + '/admin/SignIn');
      await page.fill('#Input_Email', USER);
      await page.fill('#Input_Password', PASSWORD);
      await Promise.all([page.waitForURL(u => !u.pathname.startsWith('/admin/SignIn')), page.click('button[type=submit]')]);
    } else if (signIn === 'account') {
      await page.goto(BASE + '/account/signin');
      await page.fill('#Input_Email', ACCOUNT);
      await page.fill('#Input_Password', ACCOUNT_PASSWORD);
      await Promise.all([page.waitForURL(u => !u.pathname.startsWith('/account/signin')), page.click('button[type=submit]')]);
    }
    return { ctx, page };
  }

  async function looksRight(page, url, mode) {
    const response = await page.goto(BASE + url, { waitUntil: 'networkidle' });
    expectEqual(response.status(), 200, url + ' status');
    await page.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
    expectEqual(await page.locator('h1').count(), 1, url + ' h1');
    const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px`);
    expectEqual(await page.locator('[style]').count(), 0, url + ' elements with an inline style');
    expectEqual(await page.locator('script:not([src])').count(), 0, url + ' inline scripts');
    const csp = response.headers()['content-security-policy'] || '';
    expectTrue(csp.includes("default-src 'self'") && !csp.includes('unsafe-inline'), url + ' has the strict policy: ' + csp);
    // The colours are the toolkit's in both themes: the text is not the colour of the page.
    const [fg, bg] = await page.evaluate(() => { const s = getComputedStyle(document.body); return [s.color, s.backgroundColor]; });
    expectTrue(fg !== bg, `${url} text and background differ (${fg} on ${bg})`);
  }

  const modes = [
    ['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }],
    ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }],
    ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, colorScheme: 'light' }],
  ];

  // ---------------------------------------------------------------- the account: sign-up, the mail, the sign-in
  console.log('A Mattiverse account');
  let hasAccount = false;
  {
    const { ctx, page } = await context({ viewport: { width: 1360, height: 900 } }, null);
    await check('without an account the API gives no new name', async () => {
      const r = await fetch(BASE + '/api/v1/instances', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: 'nobody' }) });
      expectEqual(r.status, 403, 'refused');
      expectEqual((await r.json()).error, 'account-required', 'the code');
    });
    if (service.mail) {
      await check('the sign-up sends a link; until it is opened the sign-in says so', async () => {
        const since = Date.now() - 1000;
        await page.goto(BASE + '/account/signup');
        await page.fill('#Input_Email', ACCOUNT);
        await page.fill('#Input_Password', 'short');
        await page.fill('#Input_ConfirmPassword', 'short');
        await page.click('button[type=submit]');
        expectTrue(await page.locator('.mat-field.is-invalid').count() >= 1, 'the toolkit checks the length first');
        await page.fill('#Input_Password', ACCOUNT_PASSWORD);
        await page.fill('#Input_ConfirmPassword', ACCOUNT_PASSWORD);
        await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
        expectTrue((await page.locator('.mat-alert--success').innerText()).includes('Check your mail'), 'the page says so');
        const text = await mailFor(service.mail, ACCOUNT, 'Confirm your Mattiverse account', since);
        const link = text.match(/https?:\/\/\S+\/account\/confirm\?token=[A-Za-z0-9_-]+/)[0];
        await page.goto(BASE + '/account/signin');
        await page.fill('#Input_Email', ACCOUNT);
        await page.fill('#Input_Password', ACCOUNT_PASSWORD);
        await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
        expectTrue((await page.locator('.mat-alert--danger:visible').innerText()).includes('confirm your e-mail address first'), 'not yet');
        await page.goto(link);
        await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
        expectEqual(await page.locator('h1').innerText(), 'Your account is ready', 'confirmed');
        hasAccount = true;
      });
    }
    await ctx.close();
  }

  // ---------------------------------------------------------------- a MatOS links through the device flow
  let installationKey = null;
  let addressKey = null;
  const installation = 'e2e' + Date.now().toString(36).slice(-6);
  if (hasAccount) {
    console.log('Linking a MatOS');
    const { ctx, page } = await context({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }, 'account');
    await check('the code of a MatOS is confirmed on its page, and MatOS gets its key', async () => {
      const start = await (await fetch(BASE + '/api/v1/link', {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'User-Agent': 'MatOS/e2e' }, body: JSON.stringify({ label: 'Browser check' }),
      })).json();
      expectTrue(/^[A-Z]{4}-[A-Z]{4}$/.test(start.userCode), 'a code: ' + start.userCode);
      await page.goto(start.verificationUriComplete.replace(/^https?:\/\/[^/]+/, BASE));
      expectEqual(new URL(page.url()).pathname, '/account/link', 'the page of the code');
      expectTrue((await page.locator('dl').innerText()).includes(start.userCode), 'it shows the code');
      await page.fill('#Label', 'Browser check');
      await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]:not([formnovalidate])')]);
      expectTrue((await page.locator('.mat-alert--success').innerText()).includes('is linked to your account'), 'linked');
      const token = await (await fetch(BASE + '/api/v1/link/token', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ deviceCode: start.deviceCode }) })).json();
      expectTrue(/^mvi_/.test(token.key || ''), 'the key of the installation');
      installationKey = token.key;
    });
    await check('with its key MatOS gets a free address of the account, and the portal lists it', async () => {
      const r = await fetch(BASE + '/api/v1/installation/addresses', {
        method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + installationKey }, body: JSON.stringify({ name: installation }),
      });
      expectEqual(r.status, 201, 'created');
      addressKey = (await r.json()).key;
      await page.goto(BASE + '/account');
      expectTrue((await page.locator('table').innerText()).includes('Browser check'), 'the MatOS is listed');
      await page.goto(BASE + '/account/addresses');
      expectTrue((await page.locator('table').innerText()).includes(`${installation}.my.mattiverse.de`), 'its address is listed');
    });
    await ctx.close();
  }

  // ---------------------------------------------------------------- every page
  console.log('Every page, light, dark and on a phone');
  for (const [mode, options] of modes) {
    const admin = await context(options, 'admin');
    // The page of an installation only when the check above got it a name.
    const pages = adminPages(installation).filter(u => addressKey || !u.includes(installation));
    await check(`${mode}: ${pages.length} pages of the admin area load, have one h1, no inline style and do not scroll sideways`, async () => {
      for (const url of pages) { await looksRight(admin.page, url, mode); }
      if (hasAccount) {
        await admin.page.goto(BASE + '/admin/Accounts?q=' + encodeURIComponent(ACCOUNT));
        const href = await admin.page.locator('a[href*="/admin/Accounts/Details"]').first().getAttribute('href');
        await looksRight(admin.page, href, mode);
      }
    });
    await admin.ctx.close();

    if (hasAccount) {
      const portal = await context(options, 'account');
      await check(`${mode}: ${portalPages.length} pages of the portal load, have one h1, no inline style and do not scroll sideways`, async () => {
        for (const url of portalPages) { await looksRight(portal.page, url, mode); }
        await looksRight(portal.page, `/account/address?name=${installation}`, mode);
      });
      await portal.ctx.close();
    }

    const visitor = await context(options, null);
    await check(`${mode}: ${publicPages.length} public pages load, have one h1, no inline style and do not scroll sideways`, async () => {
      for (const url of publicPages) { await looksRight(visitor.page, url, mode); }
      expectEqual((await visitor.ctx.cookies()).filter(c => !c.name.startsWith('matos-services.af')).length, 0, 'a public page sets no cookie but the form token of the portal');
    });
    await visitor.ctx.close();
  }

  // ---------------------------------------------------------------- the portal
  if (hasAccount) {
    console.log('The portal');
    const { ctx, page } = await context({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }, 'account');
    let key = '';
    const name = 'e2e' + Math.random().toString(36).slice(2, 9);
    await check('the menu opens on a phone', async () => {
      await page.goto(BASE + '/account');
      await page.click('[data-nav-toggle]');
      await page.waitForTimeout(300);
      expectTrue(await page.locator('#mat-nav .mat-nav__item[href="/account/addresses"]').isVisible(), 'the menu shows its items');
    });
    await check('the theme button cycles through three themes and saves each choice', async () => {
      await page.setViewportSize({ width: 1360, height: 900 });
      await page.goto(BASE + '/account');
      for (let i = 0; i < 3; i++) {
        const [response] = await Promise.all([page.waitForResponse(r => r.url().endsWith('/account/api/theme')), page.click('[data-theme-toggle]')]);
        expectTrue(response.status() < 300, 'the choice is saved: ' + response.status());
      }
      await page.setViewportSize({ width: 390, height: 844 });
    });
    await check('a name for a router: the live check, the key once with the settings, wrapped on a phone', async () => {
      await page.goto(BASE + '/account/address');
      await page.fill('#name', name);
      await page.waitForFunction(() => /is free\./.test(document.getElementById('name-status').textContent), null, { timeout: 5000 });
      await page.check('input[name=Kind][value=dyndns]');
      expectTrue(await page.locator('#InstallationId').isHidden(), 'no MatOS to choose for a router');
      await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
      expectEqual(await page.locator('h1').innerText(), `${name}.my.mattiverse.de is ready`, 'the title');
      key = (await page.locator('#key').innerText()).trim();
      expectTrue(/^mos_/.test(key), 'the key: ' + key);
      expectTrue(await page.locator('[data-copy]:visible').count() >= 2, 'the copy buttons show where the script runs');
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `the key and the settings wrap on a phone (${wide}px sideways)`);
    });
    await check('the DynDNS page offers the account, and Manage takes the key of the portal', async () => {
      await page.goto(BASE + '/dyndns');
      expectTrue((await page.locator('#pick-title').innerText()).includes('Mattiverse account'), 'a new name comes from the account');
      await page.goto(BASE + '/dyndns/manage');
      await page.fill('#name', name);
      await page.fill('#key', key);
      await Promise.all([page.waitForURL(u => u.pathname === '/dyndns/manage'), page.click('button[type=submit]')]);
      expectEqual(await page.locator('h1').innerText(), `${name}.my.mattiverse.de`, 'signed in with the key');
    });
    await check('the second step: the code of an app turns it on, the recovery codes show once, the password turns it off', async () => {
      await page.goto(BASE + '/account/secondstep');
      expectTrue(await page.locator('svg.msv-qr').isVisible(), 'the QR code');
      const secret = (await page.locator('#secret').innerText()).trim();
      await page.fill('#code', totp(secret));
      await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
      expectEqual(await page.locator('h1').innerText(), 'Your recovery codes', 'on');
      expectEqual((await page.locator('#codes').innerText()).trim().split('\n').length, 10, 'ten recovery codes');
      const fresh = await browser.newContext();
      const p = await fresh.newPage();
      await p.goto(BASE + '/account/signin');
      await p.fill('#Input_Email', ACCOUNT);
      await p.fill('#Input_Password', ACCOUNT_PASSWORD);
      await Promise.all([p.waitForLoadState('networkidle'), p.click('button[type=submit]')]);
      expectTrue(await p.locator('#code').isVisible(), 'the sign-in asks for the code');
      await fresh.close();
      await page.goto(BASE + '/account/settings?tab=security');
      await page.fill('#Current', ACCOUNT_PASSWORD);
      await page.click('button[type=submit].mat-btn--danger');
      // The question of the toolkit (data-confirm): its dialog, then the form goes.
      await Promise.all([page.waitForURL(u => u.search.includes('tab=security')), page.locator('dialog[open] button[value=ok]').click()]);
      await page.waitForLoadState('networkidle');
      expectTrue((await page.locator('main').innerText()).includes('Off'), 'off again');
    });
    await check('deleting the account gives its names back', async () => {
      await page.goto(BASE + '/account/settings?tab=delete');
      await page.fill('#Current', ACCOUNT_PASSWORD);
      await page.check('input[name=Sure]');
      await page.click('button[type=submit].mat-btn--danger');
      await Promise.all([page.waitForURL(u => u.pathname === '/'), page.locator('dialog[open] button[value=ok]').click()]);
      expectTrue((await page.locator('.mat-alert--success').first().innerText()).includes('were deleted'), 'the start page says so');
      const free = await (await fetch(BASE + `/api/v1/names/${installation}`)).json();
      expectTrue(free.available, `${installation} is free again`);
      const router = await (await fetch(BASE + `/api/v1/names/${name}`)).json();
      expectTrue(router.available, `${name} is free again`);
      const gone = await fetch(BASE + '/api/v1/installation', { headers: { Authorization: 'Bearer ' + installationKey } });
      expectEqual(gone.status, 401, 'the key of the MatOS is refused');
      installationKey = null;
      addressKey = null;
    });
    await ctx.close();
  }

  // ---------------------------------------------------------------- the admin area
  console.log('The admin area');
  {
    const { ctx, page } = await context({ viewport: { width: 1360, height: 900 } }, 'admin');
    await check('a stranger is sent to the sign-in', async () => {
      const stranger = await browser.newContext();
      const p = await stranger.newPage();
      await p.goto(BASE + '/admin/Installations');
      expectTrue(new URL(p.url()).pathname === '/admin/SignIn', 'went to ' + p.url());
      await p.goto(BASE + '/account/addresses');
      expectTrue(new URL(p.url()).pathname === '/account/signin', 'the portal too: ' + p.url());
      await stranger.close();
    });
    await check('the theme button cycles through three themes and saves each choice', async () => {
      await page.goto(BASE + '/admin');
      for (let i = 0; i < 3; i++) {
        const [response] = await Promise.all([page.waitForResponse(r => r.url().endsWith('/admin/api/theme')), page.click('[data-theme-toggle]')]);
        expectTrue(response.status() < 300, 'the choice is saved: ' + response.status());
      }
    });
    await check('the menu opens on a phone and names the accounts', async () => {
      await page.setViewportSize({ width: 390, height: 844 });
      await page.goto(BASE + '/admin');
      await page.click('[data-nav-toggle]');
      await page.waitForTimeout(300);
      expectTrue(await page.locator('#mat-nav .mat-nav__item[href="/admin/Accounts"]').isVisible(), 'the menu shows Accounts');
      await page.setViewportSize({ width: 1360, height: 900 });
    });
    await ctx.close();
  }

  await check('no script errors and no refusals of the content security policy', async () => {
    expectEqual(errors, [], 'errors');
  });

  if (addressKey) {
    await fetch(BASE + '/api/v1/instance', { method: 'DELETE', headers: { Authorization: 'Bearer ' + addressKey } });
  }
  await browser.close();
  await service.stop();

  const failed = results.filter(r => !r.ok);
  console.log(`\n${results.length - failed.length} of ${results.length} checks passed`);
  process.exit(failed.length ? 1 : 0);
})().catch(e => {
  console.error(e);
  process.exit(1);
});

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
