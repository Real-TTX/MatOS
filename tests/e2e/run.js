// End-to-end checks of the pages of MatOS in a real browser (Playwright's headless shell) against a running stack.
//   ./scripts/redeploy.ps1 && cd tests/e2e && npm install && node run.js [http://localhost:8030]
// The first start (Welcome, the account, the engines, the way to the apps) needs a MatOS without any account: a throwaway stack (./scripts/redeploy.ps1 -Fresh,
// in Production, or a second MatOS with its own volume), then  node run.js --first-start [url]. It creates the account anna@example.com and stops on the
// screen of the engines (its Next starts real installs): MATOS_FIRST_START_INSTALL=1 goes on, and the engines are installed.
// It signs in with the account of the development stack (admin@example.com / Start12345, set MATOS_USER and MATOS_PASSWORD for another one) and
// changes nothing that it does not remove again: the plans and targets it creates are deleted at the end. Exit code 1 when a check fails.
// After a first start the person signs in through MatIdentity (MatOS forgot the local password, docs/ARCHITECTURE.md "The first start"): MATOS_SSO=1 signs in there.
// A test install reached at its free address through a local edge (CLAUDE.md, "Testing the engines"): MATOS_BROWSER_ARGS passes arguments to the browser
// (--host-resolver-rules="MAP *.<name>.my.mattiverse.de:443 127.0.0.1:18443"), MATOS_INSECURE=1 accepts a certificate of a test CA.
// Nodes (docs/ARCHITECTURE.md "Nodes"): without more a node at an address that does not answer is added, tested and removed again. MATOS_E2E_NODE="<host>:<port>:<user>"
// adds a real one; MATOS_E2E_NODE_CONTAINER names the container of that test node, where the key is put (docker exec), and MATOS_E2E_NODE_APP the catalog id
// of a small app that is installed there (the form shows the volumes of the node once it is chosen; Files shows the node and the app's volume there, a file goes up
// and comes back, the tab Storage has its size; a file copied to this machine and moved back as a job; its networks on the node, All apps there, then Only the
// system; an app that consumes mail.smtp gets MatSMTP at the address of this machine and the relay answers there), moved to this machine and uninstalled again
// (the e2e of CLAUDE.md: a docker:dind container with sshd in the shared network).
// Volumes and the file manager (docs/ARCHITECTURE.md "Volumes and the file explorer", "The file manager"): a volume on this machine and its files in the file manager, always (it needs MatDock with apiVersion 11 and Docker here to
// plant a link). MATOS_E2E_SMB="<host>:<share>:<user>:<password>" adds an SMB share (a dperson/samba container), MATOS_E2E_FOLDER_APP the catalog id of a small app
// with a data folder (`folders`) that is installed with it on the share and uninstalled again. MATOS_E2E_ONLY=volumes runs only that section.
// MCP (docs/ARCHITECTURE.md "MCP"): a token made in the account, the endpoint called with it, then revoked. MATOS_E2E_MCP_APP=<catalog id> also installs that app
// through install_app and removes it through uninstall_app. MATOS_E2E_ONLY=mcp runs only that section.
// The log (docs/ARCHITECTURE.md "Logging"): a failed sign-in and a token made and revoked in the audit log without their secrets, the filters, a line and its request,
// the download as text and JSON lines, the settings saved and put back, the log of an app on its page, light, dark and phone. MATOS_E2E_ONLY=logs runs only that section.
// The notifications: tests raised through the API in the bell and the panel of the bell (light, dark, phone: a stack, read, swipes, Undo, Clear all), the page with
// its sliding rows, the rules, notify without a token, and with MatSMTP a test mail MatSMTP accepts. MATOS_E2E_ONLY=notifications runs only that section.
// The home screen: the menu of MatOS behind the logo, the dock the person keeps (by its menu and by dragging), the folders of the person (an app dropped on
// another, in and out, renamed, deleted), a stopped app's widget at its place, the widget gallery (add, remove, restore by a click or a drag), the size handle, a
// widget moved to another page, and All apps (searched, the keys, apps dragged back onto the desktop and into the dock, its menu, closed by Escape, a click and Back;
// a swipe up, a long press and a swipe down on a phone through CDP touch events), and the taskbar (a window filling the screen turns the dock into a bar on the
// bottom edge and reaches it; restored, the dock floats), and the menus of the window in front in the status bar (the settings: View, a link, a command,
// the keys, none for the desktop, the menu button of a window on a phone; with MATOS_E2E_MENU_APP=<id> an installed app's own menus through its window, run against
// the host name of the app's site with MATOS_SSO=1), and MatOS installed as an app (the status bar below the inset at the top from the first paint, CDP;
// on a phone no status bar, the app MatOS first in the dock, never removed, its panel; the theme changed in place by the button, the device and another tab:
// the windows and the theme-color follow, no reload), and free positioning (an app dragged to an empty cell with a gap before it, after a reload still there,
// another dropped on it moves it aside, the arrow keys, a phone shows everything), and a window that loads (its icon in a ring while it opens, the thin bar of a
// link in it, "still loading", a page that cannot load says so, an icon clicked bounces), and the menu of an open app's icon (its window first: Fill the
// screen, Restore, Close; the bar's menu; Shift+F10 and the arrows). MATOS_E2E_ONLY=home runs only that section.
// The backup tasks (Hyper Backup's look: the strip, the cards, a task's page and tabs, the wizard, the restore; light, dark, phone, a window) with what the stack has;
// for real MATOS_E2E_BACKUP_APP=<slug of an installed app> (copied live) and optionally MATOS_E2E_FTP="<host>:<port>:<user>:<password>:<folder>[:none|explicit|implicit]" (a throwaway FTP server; else this machine)
// make a volume and a task for the app and the volume in the wizard, run it, look at its page, restore the volume as a copy through the guided restore and
// remove all of it again. MATOS_E2E_ONLY=backups runs only that section.
// The Mattiverse account (docs/SERVICES.md "Linking a MatOS"): MATOS_E2E_CLOUD_PORT=<port> starts a local `dotnet run` of MatOS Services on that port (all
// addresses, service-run.js) for a MatOS whose MatOS__ServicesUrl is http://host.docker.internal:<port> (a second MatOS, never the shared dev stack): an
// account is created there (the link of its mail), MatOS signs in with it in Settings, Address (the code confirmed in the portal), gets a free address of the
// account, the portal lists the MatOS and the address, MatOS unlinks, and the account is deleted. MATOS_E2E_ONLY=cloud runs only that section.
// The update screen: simulated updates of this computer and of MatOS (Development only) lock the home screen, a window and a second tab, light, dark and on a
// phone; a failure offers what happened; a MatOS that does not answer for a while is waited for. MATOS_E2E_ONLY=updates runs only that section
// (MATOS_E2E_SHOTS=<folder> keeps pictures).
// Cancel on Activity: two tasks that only wait (Development: /api/jobs/simulate), the first runs and says for how long, its last output and what waits behind
// it; Cancel drops the one that waits (its row) and stops the one that runs (its page). MATOS_E2E_ONLY=jobs runs only that section.
// Restart this computer…: in Development it only pretends (MatOS__SimulateHostRestart: MatDock is never asked; the checks refuse to click without the mark of
// the simulation). Settings, Updates offers it in the block of this computer and names a task that runs first; the menu of MatOS asks, names the task, and
// Restart anyway locks the home screen with the update screen until the computer is back. MATOS_E2E_ONLY=restart runs only that section (updates runs it too).
// The App Builder: its pages, its tile, and with MATOS_E2E_AI_STUB=aistub (tests/e2e/builder-stub, playing MatAi) an app written, built, installed, changed, taken
// back, backed up and removed. MATOS_E2E_ONLY=builder runs only that section.
// Vaultwarden (docs/INTEGRATION.md "Vaultwarden"): MATOS_E2E_VAULTWARDEN=1 installs it from the store (on this PC a catalog copy with a subnet in /data/catalog), checks
// its container, its page (the window, the warning without https), its API, the admin page with its token, a test mail through MatSMTP, and a throwaway person of People
// (invited, the link of the invitation read from MatSMTP's spool) who signs in through the single sign-on, sets a master password and unlocks the vault in a second
// browser; then removes the person and the app with its data. Without a domain the app is http, which Bitwarden's web vault refuses: the browser then sees it over
// https and the requests go to http (route), as a domain would serve it. MATOS_E2E_ONLY=vaultwarden runs only that section.
// Networks (docs/ARCHITECTURE.md "Networks"): Settings, Networks and the tab Network of an app, light, dark and on a phone; with MatDock apiVersion 14 a throwaway
// group is made, offered before an install, renamed and removed. MATOS_E2E_ONLY=networks runs only that section.
const { chromium } = require('playwright-core');
const { execFileSync } = require('child_process');

const FIRST_START = process.argv.includes('--first-start');
const BASE = (process.argv.slice(2).find(a => !a.startsWith('--')) || process.env.BASE || 'http://localhost:8030').replace(/\/$/, '');
const USER = process.env.MATOS_USER || 'admin@example.com';
const PASSWORD = process.env.MATOS_PASSWORD || 'Start12345';
const SSO = process.env.MATOS_SSO === '1';
// each argument starts with -- (a value may hold spaces, as the rules of the resolver do)
const BROWSER_ARGS = (process.env.MATOS_BROWSER_ARGS || '').trim().split(/\s+(?=--)/).filter(Boolean);
const results = [];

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

const pages = [
  '/', '/Home', '/Apps', '/Store', '/Store/Install?id=matfile', '/Backups', '/Backups/History', '/Backups/Restore', '/Backups/Create', '/Backups/Plan', '/Backups/Targets', '/Backups/TargetEdit', '/Volumes', '/Volumes/Edit', '/Jobs', '/Tasks',
  '/Users', '/Users/Edit', '/Settings', '/Settings/Address', '/Settings/Engines', '/Settings/Nodes', '/Settings/NodeAdd', '/Settings/Networks', '/Settings/NetworkEdit', '/Settings/Store', '/Settings/Source', '/Settings/Updates', '/Settings/System', '/Settings/Logs', '/Settings/Logs?view=audit', '/Settings/Logs?view=settings', '/Account/Profile', '/Account/Profile?tab=home', '/Account/Profile?tab=password', '/Account/Profile?tab=security', '/Account/Tokens', '/Account/TokenAdd', '/Account/Notifications',
  '/Notifications', '/Builder', '/Builder/New',
  '/Start',
  // People (docs/ARCHITECTURE.md "People"): the lists and the two forms; a person and a group need an id and are looked at in people()
  '/People', '/People/Groups', '/People/Edit', '/People/GroupEdit',
];

(async () => {
  const browser = await chromium.launch({ ...__launchTarget('msedge'), headless: true, args: BROWSER_ARGS }).catch(() => chromium.launch({ ...__launchTarget('chrome'), headless: true, args: BROWSER_ARGS }));
  if (process.env.MATOS_INSECURE === '1') {
    const plain = browser.newContext.bind(browser);
    browser.newContext = options => plain({ ...options, ignoreHTTPSErrors: true });
  }
  const errors = [];

  if (FIRST_START) {
    await firstStart(browser, errors);
    return;
  }

  async function signedIn(options) {
    const ctx = await browser.newContext(options);
    const page = await ctx.newPage();
    page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
    page.on('console', m => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) { errors.push(page.url() + ': ' + m.text()); } });
    // MatOS's own form (?local=1): with MatIdentity connected the page would go there, and its address may not be reachable from this browser
    if (SSO) {
      // MatOS's sign-in goes on to MatIdentity, which brings the person back
      await page.goto(BASE + '/Account/Login');
      await page.locator('input[type=email], input[name*="user" i], input[name*="mail" i]').first().fill(USER);
      await page.locator('input[type=password]').first().fill(PASSWORD);
      await Promise.all([page.waitForURL(u => u.origin === new URL(BASE).origin && !u.pathname.startsWith('/Account/')), page.locator('button[type=submit]').first().click()]);
      return { ctx, page };
    }
    await page.goto(BASE + '/Account/Login?local=1');
    await page.fill('#Input_Username', USER);
    await page.fill('#Input_Password', PASSWORD);
    await Promise.all([page.waitForURL(u => !u.pathname.startsWith('/Account/Login')), page.click('button[type=submit]')]);
    return { ctx, page };
  }

  const modes = [
    ['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }],
    ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }],
    ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, colorScheme: 'light' }],
  ];

  console.log('Every page, light, dark and on a phone');
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    await check(`${mode}: ${pages.length} pages load, have one h1 and do not scroll sideways`, async () => {
      for (const url of pages) {
        const response = await page.goto(BASE + url, { waitUntil: 'networkidle' });
        expectEqual(response.status(), 200, url + ' status');
        await page.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
        expectEqual(await page.locator('h1').count(), 1, url + ' h1');
        const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px`);
        expectEqual(await page.locator('[style]').count(), 0, url + ' elements with an inline style');
      }
    });
    await ctx.close();
  }

  const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
  if (['volumes', 'mcp', 'notifications', 'home', 'backups', 'cloud', 'updates', 'builder', 'vaultwarden', 'sources', 'logs', 'apppage', 'install', 'people', 'nodes', 'jobs', 'restart', 'networks'].includes(process.env.MATOS_E2E_ONLY)) {
    if (process.env.MATOS_E2E_ONLY === 'networks') {
      console.log('Networks');
      await networks(signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'jobs') {
      console.log('Cancel on Activity');
      await jobsCancel(page);
    } else if (process.env.MATOS_E2E_ONLY === 'restart') {
      console.log('Restart this computer');
      await hostRestart(signedIn);
    } else if (process.env.MATOS_E2E_ONLY === 'nodes') {
      console.log('Nodes');
      await nodes(page);
    } else if (process.env.MATOS_E2E_ONLY === 'people') {
      console.log('People');
      await people(page, signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'apppage') {
      console.log('The page of an app');
      await appPage(signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'install') {
      console.log('Before you install');
      await installChoices(signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'logs') {
      console.log('The log and the audit log');
      await logs(browser, page, signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'sources') {
      console.log('App sources');
      await sources(page);
    } else if (process.env.MATOS_E2E_ONLY === 'vaultwarden') {
      console.log('Vaultwarden');
      await vaultwarden(browser, page);
    } else if (process.env.MATOS_E2E_ONLY === 'builder') {
      console.log('The App Builder');
      await builder(page, signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'updates') {
      console.log('The update screen');
      await updateScreen(signedIn, modes);
      console.log('Restart this computer');
      await hostRestart(signedIn);
      console.log('The updates of the apps');
      await appUpdates(signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'backups') {
      console.log('Backup tasks');
      await backupTasks(signedIn, modes);
      console.log('Backup tasks for real');
      await backupPlans(page);
    } else if (process.env.MATOS_E2E_ONLY === 'cloud') {
      console.log('The Mattiverse account');
      await cloud(browser, page);
    } else if (process.env.MATOS_E2E_ONLY === 'home') {
      console.log('The menu of MatOS, the dock and the folders');
      await homeMenuDockFolders(page, signedIn);
      await homeFolderColour(page);
      console.log('The menus of the window in front');
      await homeAppMenus(page, signedIn);
      console.log('The look Retro');
      await homeRetro(signedIn);
      await homeModern(signedIn);
      console.log('Installed as an app: the status bar and the theme');
      await homeInstalled(signedIn);
      console.log('Free positioning: the cells');
      await homeCells(signedIn);
      console.log('A window that loads');
      await homeLoading(signedIn);
      console.log('The menu of an open app');
      await homeIconMenu(signedIn);
      console.log('The window of a launcher');
      await homeLauncherWindow(signedIn);
      console.log('A phone: hold and move, nothing selected');
      await homeTouch(signedIn);
    } else if (process.env.MATOS_E2E_ONLY === 'notifications') {
      console.log('Notifications');
      await notifications(signedIn, modes);
    } else if (process.env.MATOS_E2E_ONLY === 'mcp') {
      console.log('MCP');
      await mcp(page);
    } else {
      console.log('Volumes and the file explorer');
      await volumes(page);
    }
    await check('no script errors on any page', async () => { expectEqual(errors, [], 'errors'); });
    await browser.close();
    const failedOnly = results.filter(r => !r.ok).length;
    console.log(`
${results.length - failedOnly} of ${results.length} checks passed`);
    process.exit(failedOnly ? 1 : 0);
  }

  console.log('The shell');
  await check('the theme is chosen in the menu of the person (not in the status bar): System, Light and Dark, each saved, the menu stays open', async () => {
    await page.goto(BASE + '/');
    expectEqual(await page.locator('.os-status [data-theme-toggle], .os-status [data-theme-set]').count(), 0, 'no theme button in the status bar');
    const before = await page.evaluate(() => document.documentElement.getAttribute('data-theme') || 'system');
    await page.click('.os-status [data-os-menu="os-user-menu"]');
    const order = ['light', 'dark', 'system'].filter(t => t !== before).concat([before]);
    for (const want of order) {
      const [response] = await Promise.all([page.waitForResponse(r => r.url().endsWith('/api/theme')), page.click('#os-user-menu [data-theme-set="' + want + '"]')]);
      expectEqual(response.status(), 204, want + ': the choice is saved');
      expectEqual(await page.evaluate(() => document.documentElement.getAttribute('data-theme') || 'system'), want, want + ': the theme');
      expectEqual(await page.getAttribute('#os-user-menu [aria-pressed="true"]', 'data-theme-set'), want, want + ': pressed in the menu');
      expectTrue(await page.isVisible('#os-user-menu'), want + ': the menu stays open');
    }
    await page.keyboard.press('Escape');
  });
  console.log('The Task Manager');
  await check('the Task Manager: the host in five cards, the list in parts, an app opens to its containers', async () => {
    await page.goto(BASE + '/Tasks');
    expectEqual(await page.locator('.mv-tm-card').count(), 5, 'processor, memory, network, disk activity, storage');
    expectTrue(await page.locator('tbody.mv-tm-section').count() >= 1, 'at least one part (Apps, System, Something else)');
    const group = page.locator('tbody.mv-tm-group:has([data-group-toggle])').first();
    const toggle = group.locator('[data-group-toggle]');
    if ((await toggle.getAttribute('aria-expanded')) === 'true') { await toggle.click(); }
    expectTrue(!(await group.locator('tr.mv-tm-row').first().isVisible()), 'an app starts closed');
    await toggle.click();
    expectEqual(await toggle.getAttribute('aria-expanded'), 'true', 'the toggle says it is open');
    expectTrue(await group.locator('tr.mv-tm-row').first().isVisible(), 'its containers show');
    await toggle.click();
  });
  await check('the Task Manager is live: its numbers come as JSON and the charts fill', async () => {
    await page.goto(BASE + '/Tasks');
    const response = await page.waitForResponse(r => r.url().includes('handler=Live'), { timeout: 10000 });
    expectEqual(response.status(), 200, 'the numbers answer');
    const data = await response.json();
    expectEqual(data.cards.length, 5, 'five cards in the answer');
    expectTrue(Array.isArray(data.groups) && data.groups.length > 0, 'the groups in the answer');
    expectEqual(data.signature, await page.locator('#tm-list').getAttribute('data-signature'), 'the rows are those the page drew');
    if (data.measured) {
      await page.waitForFunction(() => (document.querySelector('[data-card="cpu"] [data-f="line"]').getAttribute('d') || '').startsWith('M'), null, { timeout: 15000 });
      expectTrue(await page.locator('[data-card="cpu"] svg.mv-tm-chart').isVisible(), 'the chart of the processor shows');
    }
  });
  await check('the Task Manager sorts by a column, finds a container, and acts only on what MatOS runs', async () => {
    await page.goto(BASE + '/Tasks');
    await page.click('th a.mat-table__sort[href*="sort=memory"]');
    await page.waitForURL(u => u.search.includes('sort=memory'));
    expectEqual(await page.locator('th[aria-sort="descending"]').innerText(), 'Memory', 'sorted by memory, most first');
    expectEqual(await page.locator('tbody[data-key="matos"] form').count(), 0, 'MatOS does not stop itself');
    expectEqual(await page.locator('tbody.mv-tm-group[data-section="other"] form').count(), 0, 'nothing else on the host is changed');
    expectEqual(await page.locator('tbody[data-key="app:matdock"] form').count(), 0, 'MatDock is not restarted from here');
    const name = await page.locator('tr.mv-tm-row a[href^="/Tasks/Log"]').first().innerText();
    await page.goto(BASE + '/Tasks?q=' + encodeURIComponent(name));
    expectTrue(await page.locator(`tr.mv-tm-row a:text-is("${name}"), .mv-tm-lone a:text-is("${name}")`).first().isVisible(), 'the search shows the container, its app open');
    await page.goto(BASE + '/Tasks?q=no-such-thing-anywhere');
    expectEqual(await page.locator('#tm-list .mat-empty').count(), 1, 'nothing matches says so');
  });
  await check('the log of a container opens in a window of the home screen', async () => {
    // a context of its own: the windows it opens stay out of the checks of the home screen below
    const own = await signedIn({ viewport: { width: 1360, height: 900 } });
    const page = own.page;
    await page.goto(BASE + '/');
    await page.click('.os-grid .os-app[data-window="/Tasks"]');
    await page.waitForFunction(() => { const el = document.querySelector('.os-window.is-active [data-win-title]'); return !!el && el.textContent === 'Task Manager'; });
    const frame = page.frameLocator('.os-window.is-active .os-window__frame');
    const group = frame.locator('tbody.mv-tm-group:has([data-group-toggle])').first();
    if ((await group.locator('[data-group-toggle]').getAttribute('aria-expanded')) !== 'true') { await group.locator('[data-group-toggle]').click(); }
    const link = group.locator('tr.mv-tm-row a[href^="/Tasks/Log"]').first();
    const name = await link.innerText();
    await link.click();
    await page.waitForFunction(n => { const el = document.querySelector('.os-window.is-active [data-win-title]'); return !!el && el.textContent === n; }, name);
    await page.frameLocator('.os-window.is-active .os-window__frame').locator('pre.mv-log').waitFor({ timeout: 15000 });
    expectEqual(await page.locator('.os-window').count(), 2, 'the log in a window of its own, beside the Task Manager');
    await own.ctx.close();
  });

  console.log('The home screen (MatOS)');
  const win = () => page.frameLocator('.os-window.is-active .os-window__frame');
  const winTitle = () => page.locator('.os-window.is-active [data-win-title]').innerText();
  const titled = title => page.waitForFunction(t => { const el = document.querySelector('.os-window.is-active [data-win-title]'); return !!el && el.textContent === t; }, title);
  const windows = () => page.locator('.os-window').count();
  const noWindows = () => page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
  // a window that grows out of its icon, or glides to a place, has its size only when that is over
  const settled = () => page.waitForFunction(() => !document.querySelector('.os-window.is-opening, .os-window.is-closing, .os-window.is-appearing, .os-window.is-leaving, .os-window.is-settling'));
  const box = async selector => {
    await settled();
    const b = await page.locator(selector).boundingBox(); return [b.x, b.y, b.width, b.height].map(Math.round);
  };
  await check('the home screen is its own system: a status bar, the dock, the engines in a widget and in the folder System', async () => {
    await page.goto(BASE + '/');
    expectEqual(await page.locator('.mat-nav').count(), 0, 'no menu of the toolkit');
    expectEqual(await page.locator('.os-status').count(), 1, 'the status bar');
    expectEqual(await page.locator('.os-desktop[data-wallpaper]').count(), 1, 'the wallpaper');
    // by their keys: Settings leads to Settings, Updates while an update waits (its address changes, its key does not)
    for (const key of ['s:store', 's:apps', 's:backups', 's:settings']) {
      expectEqual(await page.locator(`.os-dock a[data-dock-key="${key}"]`).count(), 1, key + ' in the dock');
    }
    for (const href of ['/Jobs', '/Tasks', '/People']) {
      expectEqual(await page.locator(`.os-grid .os-app[data-window="${href}"]`).count(), 1, href + ' on the screen');
    }
    expectEqual(await page.locator('.os-engines .os-engine').count(), 6, 'the six engines in their widget');
    await page.click('[data-os-folder="os-folder-system"]');
    expectTrue(await page.locator('#os-folder-system').isVisible(), 'the folder opens');
    expectEqual(await page.locator('#os-folder-system .os-app[data-about^="/Engines?id="]').count(), 6, 'the engines are its apps');
    await page.keyboard.press('Escape');
    expectTrue(!(await page.locator('#os-folder-system').isVisible()), 'Escape closes it');
  });
  await check('a wallpaper saved in its window shows on the home screen at once, without a reload', async () => {
    await page.goto(BASE + '/#/Account/Profile?tab=home');
    const desk = () => page.getAttribute('.os-desktop', 'data-wallpaper');
    const before = await desk();
    const radios = win().locator('form[data-os-wallpaper] input[name=wallpaper]');
    await radios.first().waitFor();
    // the window has opened: while it loads or opens, its veil takes the click
    await page.waitForFunction(() => { const w = document.querySelector('.os-window.is-active'); return w && !w.matches('.is-loading, .is-opening'); });
    const target = (await radios.evaluateAll(r => r.map(x => x.value))).find(id => id !== before && id !== 'none');
    await page.evaluate(() => { window.mvNoReload = true; });
    const save = async id => {
      await win().locator(`input[name=wallpaper][value="${id}"]`).check({ force: true });
      await win().locator('form[data-os-wallpaper] button[type=submit]').click();
      await page.waitForFunction(t => document.querySelector('.os-desktop').getAttribute('data-wallpaper') === t, id, { timeout: 10000 });
    };
    await save(target);
    expectTrue(await page.evaluate(() => window.mvNoReload === true), 'the home screen did not reload');
    await save(before);
    expectEqual(await desk(), before, 'put back');
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await noWindows();
  });
  await check('a part of MatOS opens in a window: a title, the page without its menu, Back', async () => {
    await page.goto(BASE + '/');
    await page.click('.os-dock a[data-window="/Store"]');
    await titled('Store');
    expectTrue(await page.locator('.os-window.is-active').isVisible(), 'the window is open');
    expectEqual(new URL(page.url()).hash, '#/Store', 'the address names its page');
    expectEqual(await page.locator('.os-status__app').innerText(), 'Store', 'the status bar names the window in front');
    expectEqual(await win().locator('html.mv-in-window').count(), 1, 'the page knows it is in the window');
    expectTrue(!(await win().locator('.mat-nav').isVisible()), 'without the menu of the toolkit');
    expectTrue(await page.locator('.os-window.is-active [data-win-back]').isDisabled(), 'nothing to go back to yet');
    await win().locator('a[href^="/Store/Install"]').first().click();
    await page.waitForFunction(() => !document.querySelector('.os-window.is-active [data-win-back]').disabled);
    await page.click('.os-window.is-active [data-win-back]');
    await titled('Store');
  });
  await check('yellow puts the window away and keeps the app, red closes it', async () => {
    await page.click('.os-window.is-active [data-win-min]');
    await page.waitForFunction(() => document.querySelector('.os-window').hidden);
    expectEqual(new URL(page.url()).hash, '', 'the address is the home screen again');
    expectEqual(await page.locator('.os-dock a[data-window="/Store"].is-running').count(), 1, 'the store still runs: a dot under it');
    await page.click('.os-dock a[data-window="/Store"]');
    await page.waitForFunction(() => !document.querySelector('.os-window').hidden);
    expectEqual(await winTitle(), 'Store', 'it comes back as it was');
    await page.click('.os-dock a[data-window="/Store"]');
    await page.waitForFunction(() => document.querySelector('.os-window').hidden);
    await page.click('.os-dock a[data-window="/Store"]');
    await page.waitForFunction(() => !document.querySelector('.os-window').hidden);
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await noWindows();
    expectEqual(await page.locator('.is-running').count(), 0, 'closed: no dot');
  });
  await check('the places of the windows that Mattiverse kept (mattiverse.os.*) move to matos.os.* once', async () => {
    await page.goto(BASE + '/');
    await page.evaluate(() => { localStorage.setItem('mattiverse.os.geo.e2e-legacy', '{"x":1}'); localStorage.removeItem('matos.os.geo.e2e-legacy'); });
    await page.goto(BASE + '/');
    const keys = await page.evaluate(() => [localStorage.getItem('matos.os.geo.e2e-legacy'), localStorage.getItem('mattiverse.os.geo.e2e-legacy')]);
    expectEqual(keys[0], '{"x":1}', 'moved to matos.os.geo.*');
    expectEqual(keys[1], null, 'the old key is gone');
    await page.evaluate(() => localStorage.removeItem('matos.os.geo.e2e-legacy'));
  });
  await check('several windows: the bar moves one, an edge sizes it, a click brings one to the front, the edge of the screen takes a half', async () => {
    // no window of an earlier section: one that fills the screen behind keeps the taskbar (any window that fills the screen does), and this starts from the floating dock
    await page.goto(BASE + '/');
    await page.evaluate(() => { sessionStorage.removeItem('matos.os.windows'); Object.keys(localStorage).filter(k => k.startsWith('matos.os.geo.')).forEach(k => localStorage.removeItem(k)); });
    await page.reload();
    await page.click('.os-dock a[data-window="/Store"]');
    await titled('Store');
    await page.click('.os-dock a[data-dock-key="s:settings"]');
    await titled('Settings');
    expectEqual(await windows(), 2, 'two windows side by side');
    const store = await box('.os-window:not(.is-active)');
    const before = await box('.os-window.is-active');
    expectTrue(before[0] > store[0] && before[1] > store[1], 'the second one opens a step beside the first');

    // the bar moves it
    await page.mouse.move(before[0] + 300, before[1] + 20);
    await page.mouse.down();
    await page.mouse.move(before[0] + 400, before[1] + 80, { steps: 6 });
    await page.mouse.up();
    const moved = await box('.os-window.is-active');
    expectTrue(moved[0] > before[0] + 60 && moved[1] > before[1] + 30, 'moved: ' + before + ' > ' + moved);
    expectEqual(moved.slice(2), before.slice(2), 'its size stays');

    // its left edge sizes it
    await page.mouse.move(moved[0] - 1, moved[1] + 300);
    await page.mouse.down();
    await page.mouse.move(moved[0] + 200, moved[1] + 300, { steps: 6 });
    await page.mouse.up();
    const sized = await box('.os-window.is-active');
    expectTrue(Math.abs(sized[2] - (moved[2] - 201)) <= 3 && sized[0] > moved[0] + 190, 'narrower from the left: ' + moved + ' > ' + sized);

    // a click into the page of the other one brings it to the front
    await page.mouse.click(store[0] + 12, store[1] + 300);
    await titled('Store');
    expectEqual(new URL(page.url()).hash, '#/Store', 'the address follows the window in front');
    expectEqual(await page.locator('.os-dock a[data-window="/Store"].is-front').count(), 1, 'the dock marks it');

    // a double click on the bar fills the screen, another one gives its size back
    await page.dblclick('.os-window.is-active .os-window__bar', { position: { x: 300, y: 20 } });
    const full = await box('.os-window.is-active');
    expectEqual([full[0], full[2]], [0, 1360], 'as wide as the screen');
    // filling the screen turns the dock into the taskbar, and the window reaches down to it (not under it)
    expectTrue(await page.evaluate(() => document.body.classList.contains('os-taskbar')), 'the dock is the taskbar');
    expectTrue(full[1] + full[3] <= (await box('.os-dock'))[1], 'down to the taskbar, not under it');
    await page.dblclick('.os-window.is-active .os-window__bar', { position: { x: 300, y: 20 } });
    expectEqual(await box('.os-window.is-active'), store, 'its own place again');

    // let go at the left edge of the screen: the left half
    await page.mouse.move(store[0] + 300, store[1] + 20);
    await page.mouse.down();
    await page.mouse.move(200, 300, { steps: 5 });
    await page.mouse.move(2, 300, { steps: 3 });
    expectTrue(await page.locator('.os-snap').isVisible(), 'the place it will take is shown');
    await page.mouse.up();
    const half = await box('.os-window.is-active');
    expectTrue(half[0] < 12 && Math.abs(half[2] - 668) < 6, 'the left half: ' + half);
  });
  await check('the dock is the taskbar, a reload keeps the windows, the logo shows the desktop', async () => {
    // Activity has no icon in the dock: its window gets one
    await page.evaluate(() => document.querySelector('.os-grid .os-app[data-window="/Jobs"]').click());
    await titled('Activity');
    expectEqual(await page.locator('.os-dock__win').count(), 1, 'an icon in the dock for the window of Activity');
    await page.click('.os-dock__win');
    await page.waitForFunction(() => document.querySelector('.os-window.is-active [data-win-title]').textContent !== 'Activity');
    await page.click('.os-dock__win');
    await titled('Activity');

    await page.reload();
    await titled('Activity');
    expectEqual(await windows(), 3, 'the three windows are back');
    const half = await box('.os-window:has([data-win-title]:text-is("Store"))');
    expectTrue(half[0] < 12 && Math.abs(half[2] - 668) < 6, 'the store is still the left half: ' + half);

    // the home screen refreshes itself and the windows stay
    await page.evaluate(() => new Promise(done => window.MatOSOs.refresh(done)));
    expectEqual(await windows(), 3, 'a refresh of the home screen keeps the windows');
    expectTrue((await page.locator('.os-page [data-home-key]').count()) > 5, 'and its things are there');

    // the menu of MatOS (the logo): Show the desktop puts every window away
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="desktop"]');
    await page.waitForFunction(() => [...document.querySelectorAll('.os-window')].every(w => w.hidden));
    expectEqual(new URL(page.url()).hash, '', 'the desktop: the address is the home screen');
    // the screen and the dock (the drawer All apps, once filled, marks them too)
    expectEqual(await page.locator('.os-grid .is-running, .os-dock .is-running').count(), 4, 'the three apps still run (Activity on the screen and in the dock)');

    await page.locator('.os-dock__win').click({ button: 'right' });
    await page.getByRole('menuitem', { name: 'Close all 3 windows' }).click();
    await noWindows();
    expectEqual(await page.locator('.os-dock__win').count(), 0, 'its icon left the dock');
    await page.reload();
    expectEqual(await windows(), 0, 'closed windows do not come back');
  });
  await check('an address with a page opens its window, and the settings have their tabs inside it', async () => {
    await page.goto(BASE + '/#/Settings/Engines');
    await titled('Engines');
    expectTrue(await win().locator('.mv-window-only .mat-tabs').isVisible(), 'the tabs of the settings');
    await page.evaluate(() => { location.hash = '#/Jobs'; });
    await titled('Activity');
    expectEqual(new URL(page.url()).hash, '#/Jobs', 'another address: that page in a window of its own');
    expectEqual(await windows(), 2, 'beside the first one');
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await titled('Engines');
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await noWindows();
  });
  await check('a link with data-window inside a window (the list "Getting started") opens a second window', async () => {
    await page.goto(BASE + '/#/Start');
    await titled('Getting started');
    const link = win().locator('a[data-window]').first();
    await link.waitFor();
    const title = await link.getAttribute('data-title');
    await link.click();
    await titled(title);
    expectEqual(await windows(), 2, 'beside the list');
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await titled('Getting started');
    await page.click('.os-window.is-active .os-lights [data-win-close]');
    await noWindows();
  });
  await check('a page that is gone says so in its window (a reload too), and its way home closes the window for good', async () => {
    await page.goto(BASE + '/#/Apps/Details?id=999999');
    await titled('Not found');
    await page.reload();
    await titled('Not found');
    expectEqual(new URL(page.url()).pathname, '/', 'the home screen stays');
    await win().locator('a[href="/"].mat-btn').click();
    await noWindows();
    await page.reload();
    expectEqual(await windows(), 0, 'the window does not come back');
  });
  await check('an engine opens itself in a window, its info button the page of MatOS about it', async () => {
    await page.goto(BASE + '/');
    await page.click('[data-os-folder="os-folder-system"]');
    const first = page.locator('#os-folder-system .os-app[data-about^="/Engines?id="]').first();
    const name = await first.getAttribute('data-title');
    await first.click();
    await titled(name);
    expectTrue(!(await page.locator('#os-folder-system').isVisible()), 'the folder closed');
    const opened = await first.getAttribute('data-window');
    if (opened.startsWith('/Apps/Open')) {
      const about = page.locator('.os-window.is-active [data-win-about]');
      await about.waitFor({ state: 'visible' });
      expectEqual(await about.getAttribute('aria-label'), 'About ' + name, 'the info button of its window');
      await about.click();
      await titled('About ' + name);
      expectEqual(await win().locator('h1').innerText(), name, 'the page of the engine');
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 1);
    }
    await page.click('.os-window .os-lights [data-win-close]');
    await noWindows();
  });
  await homeFolderColour(page);
  await check('the search above the dock: / focuses it, and what is typed opens All apps searching for it', async () => {
    await page.goto(BASE + '/');
    await page.keyboard.press('/');
    expectEqual(await page.evaluate(() => document.activeElement && document.activeElement.id), 'home-find', 'the search has the focus');
    await page.keyboard.type('people');
    const drawer = page.locator('#os-drawer');
    expectTrue(await drawer.isVisible(), 'All apps opens');
    expectEqual(await page.inputValue('[data-os-drawer-find]'), 'people', 'with what was typed');
    expectEqual(await drawer.locator('.os-drawer__grid > .os-app:visible').count(), 1, 'only People is left');
    expectEqual(await page.inputValue('#home-find'), '', 'the search above the dock is empty again');
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');
    await drawer.waitFor({ state: 'hidden' });
  });
  await check('the person in the status bar: account, wallpaper, sign-out and the version; an app has a menu', async () => {
    await page.goto(BASE + '/');
    await page.click('[data-os-menu="os-user-menu"]');
    expectTrue(await page.locator('#os-user-menu').isVisible(), 'the menu opens');
    expectEqual(await page.locator('#os-user-menu [data-window="/Account/Profile?tab=home"]').count(), 1, 'the wallpaper');
    expectTrue(/MatOS \S+/.test(await page.locator('#os-user-menu .os-menu__foot').innerText()), 'the version (SHELL-06)');
    await page.keyboard.press('Escape');
    await page.click('.os-grid .os-app[data-window="/People"]', { button: 'right' });
    expectTrue(await page.locator('.os-menu[role=menu]:not([id])').isVisible(), 'the menu of an app');
    expectTrue((await page.locator('.os-menu[role=menu]:not([id])').innerText()).includes('Open in a new tab'), 'a new tab');
    await page.keyboard.press('Escape');
  });
  await check('the person arranges the home screen (a right click everywhere, dragging, pages, sizes, off the screen) and the account keeps it', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    expectEqual((await page.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: token } })).status(), 204, 'the home screen as it comes');
    // Activity and People first, so that both are on the screen whatever fits on it; the rest follows as it comes.
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: token }, data: { pages: [['s:jobs', 's:people']] } })).status(), 204, 'a layout is taken');
    await page.reload({ waitUntil: 'networkidle' });
    const keys = i => page.locator('.os-page').nth(i).locator(':scope > [data-home-key]').evaluateAll(els => els.map(e => e.getAttribute('data-home-key')));
    const menu = () => page.locator('.os-menu[role=menu]:not([id])');
    const entry = text => menu().locator('.os-menu__item', { hasText: text }).first();
    const saved = () => page.waitForResponse(r => r.url().endsWith('/api/home') && r.request().method() === 'PUT');

    await page.mouse.click(1300, 800, { button: 'right' });
    const screen = await menu().innerText();
    expectTrue(/Edit the home screen/.test(screen) && /Add a page/.test(screen) && /Reset the home screen/.test(screen), 'the menu of the empty screen');
    await page.keyboard.press('Escape');

    await page.locator('[data-home-key="w:today"]').click({ button: 'right', position: { x: 30, y: 30 } });
    let put = saved();
    await entry('Wide').click();
    expectEqual((await put).status(), 204, 'a size is saved');

    // People dragged with the mouse onto the place of Activity.
    const from = await page.locator('[data-home-key="s:people"]').boundingBox();
    const to = await page.locator('[data-home-key="s:jobs"]').boundingBox();
    put = saved();
    await page.mouse.move(from.x + from.width / 2, from.y + 30);
    await page.mouse.down();
    await page.mouse.move(from.x + from.width / 2 - 20, from.y + 30, { steps: 4 });
    await page.mouse.move(to.x + 10, to.y + 30, { steps: 16 });
    await page.mouse.up();
    await put;
    const order = await keys(0);
    expectTrue(order.indexOf('s:people') < order.indexOf('s:jobs'), 'People is before Activity: ' + order.join(' '));
    expectEqual(await page.locator('.os-window').count(), 0, 'the drag opened nothing');

    await page.locator('[data-home-key="s:jobs"]').click({ button: 'right' });
    put = saved();
    await entry('To a new page').click();
    await put;
    await page.locator('[data-home-key="w:docker"]').click({ button: 'right', position: { x: 20, y: 20 } });
    put = saved();
    await entry('Remove widget').click();
    await put;

    await page.reload({ waitUntil: 'networkidle' });
    const screens = await page.locator('.os-page').count();
    expectEqual(await page.locator('.os-page:not([data-continues])').count(), 2, 'two pages of the person after a reload');
    expectEqual(await keys(screens - 1), ['s:jobs'], 'Activity alone on the last page');
    expectEqual(await page.getAttribute('[data-home-key="w:today"]', 'data-size'), 'wide', 'Today is wide');
    expectEqual(await page.locator('.os-page [data-home-key="w:docker"]').count(), 0, 'Docker is off the screen');
    expectEqual(await page.locator('.os-dots .os-dot').count(), screens, 'a dot per page');

    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Edit the home screen').click();
    expectTrue(await page.locator('.os-editbar').isVisible() && await page.locator('.os-page .os-remove').count() > 0, 'editing: the bar, a minus on each thing');
    await page.locator('[data-os-done]').click();
    expectEqual(await page.locator('.os-remove').count(), 0, 'Done ends it');

    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Reset the home screen').click();
    await Promise.all([page.waitForEvent('load'), page.locator('dialog[open] button[value="ok"]').click()]);
    // reset: the home screen as it comes (HomeLayout.OrDefault): the person's page and the page of the machine (engines, Docker, Task Manager, System)
    expectEqual(await page.locator('.os-page:not([data-continues])').count(), 2, 'reset: the two pages of the home screen as it comes');
    expectEqual(await page.locator('.os-page [data-home-key="w:docker"]').count(), 1, 'reset: Docker is back');
  });
  await check('the home screen never scrolls: what does not fit on the screen is on the next page (a large screen, a phone)', async () => {
    for (const options of [{ viewport: { width: 1360, height: 900 } }, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }]) {
      const { ctx: c, page: p } = await signedIn(options);
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      const what = options.viewport.width + 'x' + options.viewport.height;
      expectTrue(await p.evaluate(() => document.scrollingElement.scrollHeight <= window.innerHeight + 1), what + ': the page does not scroll');
      const outside = await p.evaluate(() => Array.prototype.slice.call(document.querySelectorAll('.os-page')).reduce((n, page) => {
        const bottom = page.getBoundingClientRect().bottom + 1;
        return n + Array.prototype.slice.call(page.children).filter(t => t.hasAttribute('data-home-key') && t.getBoundingClientRect().bottom > bottom && page.children.length > 1).length;
      }, 0));
      expectEqual(outside, 0, what + ': things below the end of their page');
      const screens = await p.locator('.os-page').count();
      expectTrue(screens === 1 || await p.locator('.os-dots .os-dot').count() === screens, what + ': a dot per page');
      await c.close();
    }
  });
  await check('with Today off the screen the home screen still has its one h1', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    const put = await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: token }, data: { hidden: ['w:today'] } });
    expectEqual(put.status(), 204, 'Today off the screen');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('h1').count(), 1, 'one h1');
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: token }, data: { pages: [['<x>']] } })).status(), 400, 'a key that is no key: 400');
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: token }, data: { dock: ['w:today'] } })).status(), 400, 'a widget in the dock: 400');
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: token }, data: { folders: [{ key: 'f:system', name: 'Mine', items: [] }] } })).status(), 400, 'the folder System is no folder of the person: 400');
    await page.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: token } });
  });
  console.log('The menu of MatOS, the dock and the folders');
  await homeMenuDockFolders(page, signedIn);
  console.log('The menus of the window in front');
  await homeAppMenus(page, signedIn);
  await homeRetro(signedIn);
  await homeModern(signedIn);
  await check('the wallpaper is chosen on the account and drawn on the home screen', async () => {
    const choose = async (id) => {
      await page.goto(BASE + '/Account/Profile?tab=home');
      await page.check(`input[name=wallpaper][value=${id}]`);
      await Promise.all([page.waitForURL(/tab=home/), page.click('form[action*="handler=Wallpaper"] button[type=submit]')]);
    };
    await choose('jungle');
    await page.goto(BASE + '/');
    expectEqual(await page.getAttribute('.os-desktop', 'data-wallpaper'), 'jungle', 'the picture of the account');
    const image = await page.evaluate(() => getComputedStyle(document.querySelector('.os-desktop'), '::before').backgroundImage);
    expectTrue(image.includes('wallpapers/jungle.jpg'), 'the picture is drawn: ' + image.slice(0, 120));
    await choose('orbit');
    await page.goto(BASE + '/');
    expectEqual(await page.getAttribute('.os-desktop', 'data-wallpaper'), 'orbit', 'back to the default');
  });

  await check('an administrator has two menus, the switcher shows the one with the page', async () => {
    await page.goto(BASE + '/People');
    expectEqual(await page.locator('.mat-switcher__name').innerText(), 'Administration', 'the menu of the page');
    await page.goto(BASE + '/Store');
    expectEqual(await page.locator('.mat-switcher__name').innerText(), 'MatOS', 'the menu of the launcher');
  });
  await check('the menu marks the current page and the submenu opens on its branch', async () => {
    await page.goto(BASE + '/Settings/Engines');
    expectEqual(await page.locator('.mat-nav__item--sub.is-active').innerText(), 'Engines', 'the current child');
    expectEqual(await page.locator('.mat-nav__parent').first().getAttribute('aria-expanded'), 'true', 'the branch is open');
  });

  // The updates of this computer (docs/ARCHITECTURE.md "The updates of this computer"): one state in words or the facts, buttons only where MatOS can act, the restart
  // behind a clear question. Nothing is installed and nothing restarts here: the buttons are looked at, never clicked.
  await check('Settings, Updates: the section This computer says where it stands and asks before a restart', async () => {
    await page.goto(BASE + '/Settings/Updates');
    const section = page.locator('[data-host-updates]');
    expectEqual(await section.count(), 1, 'the section');
    expectEqual(await section.locator('.mv-upd-sum__title').innerText(), 'This computer', 'its heading');
    if (!(await section.evaluate(d => d.open))) { await section.locator('summary').click(); } // a block folds when nothing waits there
    const states = await section.locator('[data-host-state]').count();
    const facts = await section.locator('.mv-facts').count();
    expectTrue(states + facts >= 1, 'a state in words or the facts');
    const state = states ? await section.locator('[data-host-state]').getAttribute('data-host-state') : 'ok';
    console.log('      this computer: ' + state + (facts ? ', ' + (await section.locator('.mv-facts').innerText()).replace(/\s+/g, ' ').slice(0, 160) : ''));
    if (state === 'outdated' || state === 'unavailable') {
      expectEqual(await section.locator('button').count(), 0, 'no buttons without an answer of the engine');
    }
    const install = section.locator('form[action*="HostInstall"] button');
    if (await install.count()) {
      expectTrue((await install.getAttribute('data-confirm') || '').includes('every app restarts'), 'install asks first');
    }
    const restart = section.locator('form[action*="HostRestart"] button');
    if (await restart.count()) {
      expectTrue(await restart.getAttribute('data-confirm-danger') !== null, 'the restart is asked as a danger');
      expectTrue((await restart.getAttribute('data-confirm') || '').includes('every app stop'), 'and says what stops');
    }
    expectEqual(await section.getByText('MatDock', { exact: false }).count(), 0, 'the engine stays out of sight'); // (the block Apps names it as an app)
  });
  await check('Settings, Updates: the night may take this computer too, its restart only when chosen', async () => {
    await page.goto(BASE + '/Settings/Updates');
    const box = page.locator('#Input_HostUpdates');
    if (!(await page.locator('#upd-auto').evaluate(d => d.open))) { await page.locator('#upd-auto > summary').click(); } // the automatic updates are a folded block at the end
    const restart = page.locator('#Input_HostRestart');
    expectEqual(await box.count(), 1, 'the choice of this computer');
    if (!(await box.isVisible())) {
      await page.check('input[name="Input.Mode"][value="apps"]'); // the window and its choices show when something updates by itself
    }
    const wasChecked = await box.isChecked();
    if (wasChecked) { await box.uncheck(); }
    expectTrue(!(await restart.isVisible()), 'the restart is hidden while the computer is not chosen');
    await box.check();
    expectTrue(await restart.isVisible(), 'and shows once it is');
    await page.goto(BASE + '/Settings/Updates'); // nothing saved
  });

  console.log('Lists');
  await check('the store: the app of the day, the Mat apps, a shelf per category with See all, the marks of the one sign-in', async () => {
    await page.goto(BASE + '/Store');
    expectEqual(await page.locator('.mv-store-spot').count(), 1, 'the spotlight');
    expectTrue(await page.locator('.mv-store-spot__shot img').count() === 1, 'with a picture');
    const spot = await page.locator('.mv-store-spot__name').innerText();
    expectTrue(await page.locator('.mv-store-hero .mv-store-tile').count() >= 4, 'the row Made for MatOS');
    expectEqual(await page.locator('.mv-store-hero .mv-store-tile__name').filter({ hasText: new RegExp('^' + spot + '$') }).count(), 0, 'the app of the day is not shown twice');
    expectTrue(await page.locator('.mv-store-shelf').count() >= 5, 'a shelf per category');
    expectTrue(await page.locator('.mv-store-shelf .mv-store-gallery').first().locator('.mat-card').count() <= 4, 'a shelf shows its first apps');
    expectTrue(await page.locator('.mv-store-mark[data-tip="One sign-in with MatOS"]').count() >= 5, 'the mark of the one sign-in');
    expectEqual(await page.locator('.mat-pager').count(), 0, 'no pager on the shelves');
    await page.locator('.mv-store-shelf__all').first().click();
    await page.waitForURL(/category=/);
    expectEqual(await page.locator('.mv-store-spot, .mv-store-shelf').count(), 0, 'See all shows the gallery of the category');
    expectTrue(await page.locator('.mv-store-results .mat-card').count() >= 5, 'every app of it');
  });
  await check('the page of an app: its pictures, the facts and more of its category', async () => {
    await page.goto(BASE + '/Store/Install?id=matphoto');
    expectTrue(await page.locator('.mv-storepage__shot img').count() >= 2, 'the pictures');
    const shot = await page.locator('.mv-storepage__shot img').first().evaluate(img => ({ ok: img.complete && img.naturalWidth > 0, alt: img.alt }));
    expectTrue(shot.alt.startsWith('MatPhoto: '), 'a picture says what it shows: ' + shot.alt);
    await page.locator('.mv-storepage__shot img').first().scrollIntoViewIfNeeded();
    await page.waitForFunction(() => { const img = document.querySelector('.mv-storepage__shot img'); return img.complete && img.naturalWidth > 0; });
    expectEqual(await page.locator('dl.mv-storepage__info dt').filter({ hasText: 'Sign-in' }).count(), 1, 'the facts');
    expectTrue(await page.locator('.mv-storepage__moreapp').count() >= 1, 'more apps of its category');
  });
  await check('the store: the search field, a filter dialog with a chip and the pager', async () => {
    await page.goto(BASE + '/Store?sort=name');
    expectEqual(await page.locator('.mat-gallery .mat-card').count(), 12, 'cards on the first page');
    expectTrue(await page.locator('.mat-pager').count() === 1, 'a pager under the gallery');
    await page.click('[data-dialog-open="store-filter"]');
    expectEqual(await page.locator('dialog#store-filter[open]').count(), 1, 'the dialog opens');
    await page.selectOption('#store-f-category', 'System');
    await page.click('dialog#store-filter button[type=submit]');
    await page.waitForURL(/category=System/);
    expectEqual(await page.locator('.mat-chip').count(), 1, 'a chip for the filter');
    expectTrue(await page.locator('.mat-gallery .mat-card').count() >= 1, 'apps of the category');
  });
  await check('the users: search by field, sort in a dialog, the key / focuses the search', async () => {
    await page.goto(BASE + '/Users?q=' + USER);
    expectEqual(await page.locator('table.mat-table tbody tr').count(), 1, 'the user is found');
    expectEqual(await page.inputValue('#users-q'), USER, 'the field shows the term');
    await page.goto(BASE + '/Users');
    await page.keyboard.press('/');
    expectEqual(await page.evaluate(() => document.activeElement && document.activeElement.id), 'users-q', 'the search has the focus');
    await page.click('[data-dialog-open="users-sort"]');
    await page.check('#users-sort-by-name');
    await page.click('dialog#users-sort button[type=submit]');
    await page.waitForURL(/sort=name/);
  });
  await check('an empty search says so and offers to reset the tools', async () => {
    await page.goto(BASE + '/Users?q=nobody-has-this-name');
    expectEqual(await page.locator('.mat-empty').count(), 1, 'the empty state');
    await page.click('.mat-empty a');
    await page.waitForURL(u => !u.search);
  });

  console.log('Forms');
  await check('a required field says what to do, in the field and in the summary', async () => {
    await page.goto(BASE + '/Backups/TargetEdit');
    await page.fill('#Input_Name', '');
    await page.click('form.mat-form button[type=submit]:not([formnovalidate])');
    await page.waitForTimeout(200);
    expectEqual(await page.locator('.mat-field.is-invalid').count(), 1, 'one invalid field');
    expectTrue((await page.locator('.mat-field.is-invalid .mat-error').innerText()).length > 0, 'a message');
    expectEqual(await page.locator('[data-validation-summary]:not([hidden])').count(), 1, 'the summary shows');
  });
  await check('what the server finds lands in the summary too', async () => {
    await page.goto(BASE + '/Account/Profile?tab=password');
    await page.fill('#Input_CurrentPassword', 'not-the-password');
    await page.fill('#Input_NewPassword', 'another-password-1');
    await page.fill('#Input_ConfirmPassword', 'another-password-1');
    await page.click('form.mat-form button[type=submit]');
    await page.waitForLoadState('networkidle');
    expectTrue(await page.locator('[data-validation-summary]:not([hidden]) li').count() >= 1, 'a message in the summary');
    expectEqual(await page.locator('.mat-field.is-invalid').count(), 1, 'the field is marked');
  });
  await check('the tab Security explains the second step and links it only where it lives, in a new tab', async () => {
    await page.goto(BASE + '/Account/Profile?tab=security');
    expectEqual(await page.locator('.mat-tabs [aria-current="page"]').filter({ hasText: 'Security' }).count(), 1, 'the tab is active');
    expectEqual(await page.locator('[aria-label="Second step"]').count(), 1, 'the card of the second step');
    const links = page.locator('[aria-label="Second step"] a.mat-btn');
    for (let i = 0; i < await links.count(); i++) {
      const href = await links.nth(i).getAttribute('href');
      expectTrue(!!href && href !== '#', 'a button goes somewhere');
      if (/^https?:/.test(href)) {
        expectEqual(await links.nth(i).getAttribute('target'), '_blank', 'the page of the second step opens in a new tab');
        expectTrue(/\/Account\/Security(\?brand=[^&]+)?$/.test(href), 'it is the page of the second step: ' + href);
      }
    }
    expectEqual(/MatIdentity/.test(await page.locator('[aria-label="Second step"]').innerText()), false, 'the tab does not name the engine');
  });
  await check('a saved task is a toast once, the wizard shows one step at a time, and deleting it asks first', async () => {
    await removeTask(page, 'E2E plan'); // one left behind by an earlier run
    try {
      await page.goto(BASE + '/Backups/Plan');
      expectEqual(await page.locator('.mat-steps li').count(), 5, 'five steps: what, where, when, how long, summary');
      expectEqual(await page.locator('.mat-wizard__step:visible').count(), 1, 'one step shows');
      expectTrue(await page.locator('[data-show-value="chosen"]').isHidden(), 'All apps is the first choice: the lists are hidden');
      expectEqual(await page.locator('input[name="Input.TimeZone"]').inputValue() !== '', true, 'the browser named its time zone');
      await page.click('[data-wizard-next]');
      expectTrue(/Step 2 of 5/.test(await page.locator('[data-wizard-status]').innerText()), 'Continue goes to Where');
      await page.click('[data-wizard-next]');
      await page.check('input[name="Input.Repeat"][value="Weekly"]');
      expectTrue(await page.locator('#Input_Weekday').isVisible() && await page.locator('#Input_Time').isVisible(), 'every week asks for the day and the time');
      await page.check('input[name="Input.Repeat"][value="Daily"]');
      expectTrue(await page.locator('#Input_Weekday').isHidden(), 'every day does not ask for the day');
      await page.click('[data-wizard-next]');
      await page.click('[data-wizard-next]');
      expectTrue(/Step 5 of 5/.test(await page.locator('[data-wizard-status]').innerText()), 'the summary is the last step');
      expectTrue(/Every day at 03:00/.test(await page.locator('[data-bk-sum="when"]').innerText()), 'the summary says when');
      await page.fill('#Input_Name', 'E2E plan');
      await Promise.all([page.waitForURL(u => u.pathname === '/Backups'), page.click('[data-wizard-submit]')]);
      await page.locator('.mat-toast').first().waitFor({ timeout: 5000 });
      expectTrue(await page.locator('.mat-toast').count() >= 1, 'a toast says it was saved');
      const card = page.locator('[data-plans] [data-plan="E2E plan"]');
      expectEqual(await card.count(), 1, 'the task is listed');
      expectTrue(/Every day at 03:00/.test(await card.innerText()), 'it says when in words: ' + await card.innerText());
      expectTrue(/Never run/.test(await card.innerText()), 'a new task never ran');
      await page.goto(BASE + '/Backups');
      await page.waitForTimeout(400);
      expectEqual(await page.locator('.mat-toast').count(), 0, 'not shown a second time');
      await Promise.all([page.waitForURL(/\/Backups\/Task\?id=/), card.locator('a.mv-bk-task__head').click()]);
      await page.click('[data-menu-toggle="task-more"]');
      await page.click('[data-task-delete]');
      expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
      await Promise.all([page.waitForURL(u => u.pathname === '/Backups'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      expectEqual(await page.locator('[data-plans] [data-plan="E2E plan"]').count(), 0, 'the task is gone');
    } finally {
      try { await removeTask(page, 'E2E plan'); } catch (e) { console.log('        cleanup: ' + e.message.split(String.fromCharCode(10))[0]); } // also when a check above failed; its own error does not hide that one
    }
  });
  await check('backup targets: a third tab, a form per kind, a test, a password never shown again, deleting asks first', async () => {
    await page.goto(BASE + '/Backups/Targets');
    expectEqual(await page.locator('.mat-tabs [aria-current="page"]').filter({ hasText: 'Targets' }).count(), 1, 'the tab Targets is active');
    expectEqual(/MatDock/.test(await page.locator('main').innerText()), false, 'the page does not name the engine');
    if (await page.locator('a[href="/Backups/TargetEdit"]').count() === 0) {
      // An engine without the targets API: the page says so and offers nothing it cannot do.
      expectEqual(await page.locator('.mat-empty').count(), 1, 'the empty state says targets cannot be used now');
      return;
    }

    await page.goto(BASE + '/Backups/TargetEdit');
    const visible = name => page.locator(`[data-show-value="${name}"]`).isVisible();
    expectTrue(await visible('Sftp') && !(await visible('WebDav')) && !(await visible('Smb')), 'SFTP is the first kind, the others are hidden');
    await page.selectOption('#Input_Kind', 'WebDav');
    expectTrue(await visible('WebDav') && !(await visible('Sftp')), 'choosing WebDAV shows its fields');
    expectTrue(await page.locator('[data-show-value="Sftp"] input').first().isDisabled(), 'the hidden fields post nothing');
    await page.fill('#Input_Name', 'E2E target');
    await page.fill('#Input_Url', 'ftp://not-webdav');
    await page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])');
    await page.waitForLoadState('networkidle');
    expectTrue(/WebDAV folder/.test(await page.locator('[data-validation-summary]').innerText()), 'the server says what is wrong');

    // An SFTP target on a server that is not there: saved, the test says why it fails, the password is not rendered back.
    const sftp = (process.env.MATOS_E2E_SFTP || '127.0.0.1:9:keeper:e2e-secret-Pass1:upload/e2e').split(':');
    await page.goto(BASE + '/Backups/TargetEdit');
    await page.fill('#Input_Name', 'E2E target');
    await page.fill('#Input_Host', sftp[0]);
    await page.fill('#Input_Port', sftp[1]);
    await page.fill('#Input_Username', sftp[2]);
    await page.fill('#Input_Password', sftp[3]);
    await page.fill('#Input_Folder', sftp[4]);
    await Promise.all([page.waitForURL(/handler=Test/), page.click('button[formaction*="Test"]')]);
    expectEqual(await page.locator('[data-target-test]').count(), 1, 'the test answers');
    if (process.env.MATOS_E2E_SFTP) { expectEqual(await page.locator('[data-target-test].mat-alert--success').count(), 1, 'the connection works: ' + await page.locator('[data-target-test]').innerText()); }
    expectEqual(await page.locator('#Input_Password').inputValue(), '', 'the typed password is not sent back by the test');
    await page.fill('#Input_Password', sftp[3]);
    await Promise.all([page.waitForURL(u => u.pathname === '/Backups/Targets' || /id=\d+/.test(u.search)), page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])')]);
    if (!/TargetEdit\?id=/.test(page.url())) {
      const row = page.locator('table.mat-table tbody tr', { hasText: 'E2E target' });
      expectEqual(await row.count(), 1, 'the target is listed');
      await row.locator('a[href*="TargetEdit"]').first().click();
    }
    expectTrue(!(await page.content()).includes(sftp[3]), 'the stored password is not in the page');
    expectEqual(await page.locator('#Input_Password').getAttribute('placeholder'), 'Stored', 'the field says a password is stored');
    expectEqual(await page.locator('#Input_Kind').getAttribute('type'), 'hidden', 'the kind stays');

    await page.goto(BASE + '/Backups/Plan');
    expectTrue(await page.locator('input[name="Input.Target"][data-bk-label="E2E target"]').count() === 1, 'a task can keep its backups at the target');
    await page.goto(BASE + '/Backups/Create');
    if (await page.locator('#Destination').count() === 1) {
      expectTrue(await page.locator('#Destination option', { hasText: 'E2E target' }).count() === 1, 'a backup by hand can go to the target');
    }

    await page.goto(BASE + '/Backups/Targets');
    await page.locator('table.mat-table tbody tr', { hasText: 'E2E target' }).locator('a[href*="TargetEdit"]').first().click();
    await page.click('form.mat-form button.mat-btn--danger');
    expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
    await page.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
    await page.waitForURL(/\/Backups\/Targets/);
    expectEqual(await page.locator('table.mat-table tbody tr', { hasText: 'E2E target' }).count(), 0, 'the target is gone');
  });
  console.log('Backup tasks');
  await backupTasks(signedIn, modes);
  console.log('Backup tasks for real');
  await backupPlans(page);
  console.log('Nodes');
  await nodes(page);
  console.log('App sources');
  await sources(page);
  console.log('Volumes and the file explorer');
  await volumes(page);
  console.log('MCP');
  await mcp(page);
  console.log('The log and the audit log');
  await logs(browser, page, signedIn, modes);
  await check('the setup assistant of the menus goes where the first start stands, never to the old wizard', async () => {
    // the menu of MatOS, the classic menu and the tabs of the settings name it and lead to /Setup/Resume
    await page.goto(BASE + '/');
    expectEqual(await page.locator('#os-settings-menu a[href="/Setup/Resume"]').count(), 1, 'the menu of MatOS has it (its settings)');
    expectEqual(await page.locator('a[href="/Wizard"], a[href^="/Wizard/"]').count(), 0, 'no link to the old wizard on the home screen');
    await page.goto(BASE + '/Settings');
    expectTrue(await page.locator('a[href="/Setup/Resume"]').count() >= 1, 'the settings link it');
    expectEqual(await page.locator('a[href="/Wizard"]').count(), 0, 'no link to the old wizard in the settings');
    // it goes on at a screen of the first start, or Getting started for a MatOS set up before the runs
    for (const from of ['/Setup/Resume', '/Wizard']) {
      await page.goto(BASE + from);
      const at = new URL(page.url()).pathname;
      expectTrue(['/Setup/Progress', '/Setup/Choose', '/Setup/Engines', '/Start'].includes(at), from + ' leads to the setup assistant of today: ' + at);
    }
  });
  await check('the tour of the home screen: marks one after the other, Escape ends it', async () => {
    await page.goto(BASE + '/?tour=1');
    await page.waitForSelector('[data-ob-tour]:not([hidden])', { timeout: 5000 });
    expectEqual(await page.locator('[data-ob-tour-count]').innerText(), '1 of 4', 'the first of four marks');
    const ring = await page.locator('[data-ob-tour-ring]').boundingBox();
    const dock = await page.locator('.os-dock').boundingBox();
    expectTrue(ring && dock && ring.x <= dock.x && ring.y <= dock.y && ring.width >= dock.width, 'the ring is around the dock');
    await page.click('[data-ob-tour-next]');
    expectEqual(await page.locator('[data-ob-tour-count]').innerText(), '2 of 4', 'Next goes on');
    await page.keyboard.press('Escape');
    expectTrue(await page.locator('[data-ob-tour]').isHidden(), 'Escape ends it');
    await page.goto(BASE + '/');
    expectEqual(await page.locator('[data-ob-tour]').count(), 0, 'not shown again');
  });
  await ctx.close();

  console.log('A phone');
  const phone = await signedIn({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  await check('the menu is a drawer behind the burger button and closes again', async () => {
    await phone.page.goto(BASE + '/Apps');
    await phone.page.click('[data-nav-toggle]');
    await phone.page.waitForTimeout(350);
    expectTrue(await phone.page.evaluate(() => document.querySelector('.mat-app').classList.contains('is-nav-open')), 'open');
    await phone.page.click('.mat-nav__close');
    await phone.page.waitForTimeout(350);
    expectTrue(!(await phone.page.evaluate(() => document.querySelector('.mat-app').classList.contains('is-nav-open'))), 'closed');
  });
  await check('a dialog fills the screen', async () => {
    await phone.page.goto(BASE + '/Users');
    await phone.page.click('[data-dialog-open="users-sort"]');
    await phone.page.waitForTimeout(350);
    const box = await phone.page.locator('dialog#users-sort').boundingBox();
    expectTrue(box && box.width >= 389 && box.height >= 843, 'full screen: ' + JSON.stringify(box));
  });
  await phone.ctx.close();

  // People (docs/ARCHITECTURE.md "People"): a person's page with its tabs, joining and leaving a group through the picker, the groups in the list (also on a phone)
  // and in the head, a group's members; MatOS's accounts delete on their form. A throwaway person and group are removed again.
  // A window of their own: the one of the sections above was closed before the phone.
  const later = await signedIn({ viewport: { width: 1360, height: 900 } });
  console.log('People');
  await people(later.page, signedIn, modes);

  // A person who signs in through the single sign-on (docs/ARCHITECTURE.md "The second step"): the tab Security links MatIdentity's page of the second step (in MatOS's
  // look, ?brand=), the tab Password its sign-in password and no form for a password MatOS does not have. A throwaway person of MatIdentity (People) is given MatOS,
  // signs in through it, and is removed again with their account of MatOS. Without MatIdentity connected there is nobody to sign in that way.
  console.log('The single sign-on');
  await singleSignOn();

  if (process.env.MATOS_E2E_VAULTWARDEN === '1') {
    console.log('Vaultwarden');
    await vaultwarden(browser, later.page);
  }

  await later.ctx.close();

  // MatOS's sign-in looks like MatOS (docs/ARCHITECTURE.md): no word of MatIdentity on the way in or out; the sign-out ends on MatOS's own page.
  console.log('The sign-in and the sign-out');
  await check('the signed-out page is MatOS\'s and names no MatIdentity', async () => {
    const ctx = await browser.newContext();
    const page = await ctx.newPage();
    const response = await page.goto(BASE + '/Account/SignedOut');
    expectEqual(response.status(), 200, 'status');
    expectTrue(!/matidentity/i.test(await page.locator('body').innerText()), 'MatIdentity named');
    expectTrue(await page.locator('a[href="/Account/Login"]').count() === 1, 'a way to sign in again');
    await ctx.close();
  });
  if (SSO) {
    await check('the sign-in at MatIdentity looks like MatOS (no MatIdentity in the text or the title)', async () => {
      const ctx = await browser.newContext();
      const page = await ctx.newPage();
      await page.goto(BASE + '/Account/Login');
      await page.waitForURL(u => u.origin !== new URL(BASE).origin);
      expectTrue(!/matidentity/i.test(await page.locator('body').innerText()), 'MatIdentity named on the page');
      expectTrue(!/matidentity/i.test(await page.title()), 'MatIdentity in the title: ' + await page.title());
      await ctx.close();
    });
    await check('the sign-out ends on MatOS\'s signed-out page without a page of MatIdentity', async () => {
      const { ctx, page } = await signedIn();
      await page.goto(BASE + '/Account/Profile');
      await Promise.all([
        page.waitForURL(u => u.origin === new URL(BASE).origin && u.pathname === '/Account/SignedOut', { timeout: 15000 }),
        page.evaluate(() => document.querySelector('form[action="/Account/Logout"]').requestSubmit()),
      ]);
      await ctx.close();
    });
  }

  console.log('Notifications');
  await notifications(signedIn, modes);

  console.log('The update screen');
  await updateScreen(signedIn, modes);
  console.log('Restart this computer');
  await hostRestart(signedIn);
  console.log('Cancel on Activity');
  await jobsCancel(page);
  console.log('The updates of the apps');
  await appUpdates(signedIn, modes);

  console.log('The page of an app');
  await appPage(signedIn, modes);
  await installChoices(signedIn, modes);
  await networks(signedIn, modes);

  await check('no script errors on any page', async () => { expectEqual(errors, [], 'errors'); });

  await browser.close();
  const failed = results.filter(r => !r.ok).length;
  console.log(`\n${results.length - failed} of ${results.length} checks passed`);
  process.exit(failed ? 1 : 0);

  async function singleSignOn() {
    const admin = await signedIn({ viewport: { width: 1360, height: 900 } });
    await admin.page.goto(BASE + '/Account/Profile?tab=security');
    if (/no single sign-on yet/.test(await admin.page.locator('[aria-label="Second step"]').innerText())) {
      console.log('  skip  MatOS has no single sign-on (MatIdentity is not connected)');
      await admin.ctx.close();
      return;
    }

    const name = 'e2e-sso-' + Date.now().toString(36);
    const password = 'Quiet-Harbor-4711';
    let subject = null;
    await check('a person of MatIdentity is made in People and given MatOS', async () => {
      const p = admin.page;
      await p.goto(BASE + '/People/Edit');
      await p.fill('#Input_DisplayName', 'E2E single sign-on');
      await p.fill('#Input_UserName', name);
      await p.fill('#Input_Email', name + '@example.com');
      // the password fields wait behind the choice of a starting password
      await p.check('#password-start');
      await p.fill('#Input_Password', password);
      await p.fill('#Input_ConfirmPassword', password);
      // a new person lands on their page, on the tab Apps
      await Promise.all([p.waitForURL(/\/People\/Person\?id=.*tab=apps/), p.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
      subject = new URL(p.url()).searchParams.get('id');
      const give = p.locator('table.mat-table tbody tr', { hasText: 'MatOS' }).locator('a[href*="/People/Access"]').first();
      await Promise.all([p.waitForURL(/\/People\/Access/), give.click()]);
      await giveOn(p);
      await Promise.all([p.waitForURL(u => u.pathname !== '/People/Access'), p.click('form.mat-form button[type=submit]')]);
    });

    if (subject) {
      const sso = await browser.newContext({ viewport: { width: 1360, height: 900 } });
      const page = await sso.newPage();
      page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
      let signedInThere = false;
      await check('the person signs in through the single sign-on', async () => {
        await page.goto(BASE + '/Account/Login');
        await page.waitForURL(u => u.origin !== new URL(BASE).origin);
        await page.locator('input[type=email], input[name*="user" i], input[name*="mail" i]').first().fill(name);
        await page.locator('input[type=password]').first().fill(password);
        await Promise.all([page.waitForURL(u => u.origin === new URL(BASE).origin && !u.pathname.startsWith('/Account/'), { timeout: 15000 }), page.locator('button[type=submit]').first().click()]);
        signedInThere = true;
      });

      if (signedInThere) {
        const looks = [['light', 1360, 'light'], ['dark', 1360, 'dark'], ['phone', 390, 'light']];
        await check('the tab Security: what the second step is, and its page where it lives, light, dark and on a phone', async () => {
          for (const [mode, width, scheme] of looks) {
            await page.setViewportSize({ width, height: 844 });
            await page.emulateMedia({ colorScheme: scheme });
            await page.goto(BASE + '/Account/Profile?tab=security', { waitUntil: 'networkidle' });
            const card = page.locator('[aria-label="Second step"]');
            const link = card.locator('a.mat-btn');
            expectEqual(await link.count(), 1, mode + ': one button');
            expectTrue(/^https?:\/\/[^/]+(\/.*)?\/Account\/Security\?brand=[^&]+$/.test(await link.getAttribute('href')), mode + ': MatIdentity\'s page of the second step in MatOS\'s look: ' + await link.getAttribute('href'));
            expectEqual(await link.getAttribute('target'), '_blank', mode + ': in a new tab (the person sees the address)');
            expectEqual(await link.getAttribute('rel'), 'noopener', mode + ': without a way back into MatOS');
            expectTrue(!/MatIdentity/.test(await card.innerText()), mode + ': the tab does not name the engine');
            expectEqual(await page.locator('h1').count(), 1, mode + ': h1');
            const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
            expectTrue(wide <= 1, `${mode}: scrolls sideways by ${wide}px`);
            expectEqual(await page.locator('[style]').count(), 0, mode + ': elements with an inline style');
          }
          await page.setViewportSize({ width: 1360, height: 900 });
          await page.emulateMedia({ colorScheme: 'light' });
          const [tab] = await Promise.all([sso.waitForEvent('page'), page.locator('[aria-label="Second step"] a.mat-btn').click()]);
          await tab.waitForLoadState('networkidle');
          expectEqual(new URL(tab.url()).pathname, '/Account/Security', 'the page of the second step opens without a second sign-in');
          expectTrue(await tab.getByText('Authenticator app').count() >= 1, 'with the authenticator app');
          expectEqual(await tab.locator('[data-passkey-register]').count(), 1, 'and the passkeys');
          if (await tab.locator('html[data-app="brand"]').count() === 1) {
            expectTrue(!/matidentity/i.test(await tab.locator('body').innerText()) && !/matidentity/i.test(await tab.title()), 'in MatOS\'s look: no word of MatIdentity');
            expectEqual(await tab.locator('.mat-nav').count(), 0, 'without the menu of MatIdentity');
            expectEqual(await tab.locator('a.mat-btn', { hasText: 'Back to' }).count(), 1, 'a way back to MatOS');
          } else {
            console.log('        note: this MatIdentity shows its own account (its account pages take no brand yet)');
          }
          await tab.close();
        });
        await check('the tab Password: the sign-in password where it lives, and no form for a password MatOS does not have', async () => {
          await page.goto(BASE + '/Account/Profile?tab=password', { waitUntil: 'networkidle' });
          const link = page.locator('[aria-label="Sign-in password"] a.mat-btn');
          expectEqual(await link.count(), 1, 'one button');
          expectTrue(/\/Account\/Profile\?tab=password&brand=[^&]+$/.test(await link.getAttribute('href')), 'MatIdentity\'s password tab in MatOS\'s look: ' + await link.getAttribute('href'));
          expectEqual(await link.getAttribute('target'), '_blank', 'in a new tab');
          expectEqual(await page.locator('#Input_CurrentPassword').count(), 0, 'no form of MatOS\'s own password');
        });
      }
      await sso.close();
    }

    await check('the person and their account of MatOS are removed again', async () => {
      const p = admin.page;
      if (subject) {
        await p.goto(BASE + '/People/Edit?id=' + encodeURIComponent(subject));
        await p.click('button[formaction*="handler=Delete"]');
        await p.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
        await p.waitForURL(u => !u.pathname.startsWith('/People/Edit'));
        await p.waitForLoadState('networkidle');
      }
      // the page after the delete may still be settling: a goto it aborts (net::ERR_ABORTED, never sent) is tried once more, else the account would stay
      await p.goto(BASE + '/Users?q=' + encodeURIComponent(name)).catch(e => {
        if (!/ERR_ABORTED/.test(e.message)) { throw e; }
        return p.goto(BASE + '/Users?q=' + encodeURIComponent(name));
      });
      const row = p.locator('table.mat-table tbody tr', { hasText: name });
      if (await row.count() > 0) {
        // the account signs in through MatIdentity and names its person; Delete is on its form, not in the row (LIST-08)
        expectEqual(await row.first().locator('[data-signs-in] a[href*="/People/Person?id="]').count(), subject ? 1 : 0, 'the row links the person');
        expectEqual(await row.first().locator('button[aria-label^="Delete"]').count(), 0, 'no Delete in the row');
        await Promise.all([p.waitForURL(/\/Users\/Edit\?id=/), row.first().locator('a[href*="/Users/Edit"]').first().click()]);
        expectEqual(await p.locator('[data-account-signin] a[href*="/People/Person?id="]').count(), subject ? 1 : 0, 'the form names the person');
        await p.click('button[formaction*="handler=Delete"]');
        // wait for the delete itself, else the next goto aborts its POST and the account stays
        await Promise.all([p.waitForResponse(r => r.request().method() === 'POST' && new URL(r.url()).pathname === '/Users/Edit'), p.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        await p.waitForURL(u => u.pathname === '/Users');
        await p.waitForLoadState('networkidle');
        await p.goto(BASE + '/Users?q=' + encodeURIComponent(name));
      }
      expectEqual(await p.locator('table.mat-table tbody tr', { hasText: name }).count(), 0, 'no account of MatOS left');
    });
    await admin.ctx.close();
  }
})();

// The first start on a MatOS without any account (--first-start): Welcome, the account, the engines, the way to the apps, the one button.
// The job of a job page until it ends (asked from /api/jobs/<id>/log): it has to succeed, else the end of its log is the error. Returns its log.
async function jobEnds(page, minutes = 6) {
  const id = new URL(page.url()).searchParams.get('id');
  const deadline = Date.now() + minutes * 60000;
  for (;;) {
    const job = await page.evaluate(async i => (await fetch('/api/jobs/' + i + '/log', { headers: { Accept: 'application/json' } })).json(), id);
    if (job.finished) {
      if (job.status !== 'Succeeded') {
        throw new Error(`the job ${job.status}: ${job.error || ''} ${job.text.split('\n').filter(Boolean).slice(-4).join(' | ')}`);
      }

      await page.reload();
      return job.text;
    }

    if (Date.now() > deadline) {
      throw new Error(`the job did not end in ${minutes} minutes: ${job.text.split('\n').filter(Boolean).slice(-3).join(' | ')}`);
    }

    await page.waitForTimeout(2000);
  }
}

// Sends a form that leads to another page (url, a RegExp). When the server keeps the form instead (it answers the POST with the page again), the check fails at
// once and says what the form says, instead of waiting for a page that does not come.
async function submitTo(page, url, submit, timeout = 30000) {
  const went = page.waitForURL(url, { timeout }).then(() => 'went', e => e);
  const stayed = page.waitForResponse(r => r.request().method() === 'POST' && r.request().isNavigationRequest() && r.status() === 200, { timeout }).then(() => 'stayed', () => 'no answer');
  await submit();
  const first = await Promise.race([went, stayed]);
  if (first === 'went') {
    return;
  }

  if (first === 'stayed') {
    await page.waitForLoadState('load');
    const summary = await page.locator('[data-validation-summary]').innerText().catch(() => '');
    throw new Error('the server kept the form: ' + (summary.replace(/\s+/g, ' ').trim() || '(no message)'));
  }

  throw await went;
}

// Removes what an earlier run left behind when it stopped in the middle (the rows of a list whose key starts with a prefix), each through its page, its Remove
// and the confirmation, so that a check does not stumble over its own leftovers ("exists already"). It answers the names it removed.
async function removeLeftovers(page, list, key, prefix, remove, back) {
  await page.goto(BASE + list);
  const rows = await page.locator(`[${key}^="${prefix}"]`).evaluateAll((els, k) => els.map(e => [e.getAttribute(k), e.querySelector('a.mat-item__main').getAttribute('href')]), key);
  for (const [name, href] of rows) {
    await page.goto(BASE + href);
    await page.locator(remove).click();
    await Promise.all([page.waitForURL(back), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    console.log('        removed "' + name + '", left behind by an earlier run');
  }

  return rows.map(r => r[0]);
}

// Vaultwarden, an app of another maker (docs/INTEGRATION.md "Vaultwarden"): installed from the store, its page, its API, the admin page, a test mail, a person who
// signs in through the single sign-on and unlocks the vault with a master password, then all of it removed again. Opt-in: MATOS_E2E_VAULTWARDEN=1.
async function vaultwarden(browser, page) {
  const docker = (...args) => execFileSync('docker', args, { stdio: ['ignore', 'pipe', 'pipe'] }).toString();
  const containerOf = app => docker('ps', '--filter', `label=matos.app=${app}`, '--format', '{{.Names}}').split('\n').find(Boolean);
  const name = 'e2e-vw-' + Date.now().toString(36);
  const email = name + '@example.com';
  const password = 'Quiet-Harbor-4711';
  const master = 'Correct-Horse-Battery-Staple-9';
  let appId = null;
  let subject = null;
  let publicUrl = null;
  let container = null;

  await check('vaultwarden: it installs from the store and its container is healthy', async () => {
    await page.goto(BASE + '/Settings/Store');
    // a catalog copy in /data/catalog (an own subnet on this PC) is read again (Settings, Store)
    await page.evaluate(async () => {
      const token = document.querySelector('input[name=__RequestVerificationToken]').value;
      await fetch('/Settings/Store?handler=Reload', { method: 'POST', body: new URLSearchParams({ __RequestVerificationToken: token }) });
    });
    await page.goto(BASE + '/Store/Install?id=vaultwarden');
    expectTrue(/master password/.test(await page.locator('main').innerText()), 'the store says the vault keeps its master password');
    await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('button.mv-storepage__install:not([disabled])').first().click()]);
    const log = await jobEnds(page, 10);
    expectTrue(/Vaultwarden uses MatIdentity for identity\.oidc/.test(log), 'bound to MatIdentity');
    expectTrue(/Vaultwarden uses MatSMTP for mail\.smtp/.test(log), 'bound to MatSMTP');
    appId = new URL(BASE + await page.locator('a[href^="/Apps/Details?id="]').first().getAttribute('href')).searchParams.get('id');
    container = containerOf('vaultwarden');
    expectTrue(!!container, 'its container runs');
    for (let i = 0; i < 30 && !/healthy/.test(docker('inspect', '-f', '{{.State.Health.Status}}', container)); i++) {
      await page.waitForTimeout(2000);
    }
    expectEqual(docker('inspect', '-f', '{{.State.Health.Status}}', container).trim(), 'healthy', 'its health');
    // the start script filled Vaultwarden's own settings from the bindings; MatIdentity's public address answers from inside (the name of this machine is known there)
    const seen = docker('exec', container, 'sh', '-c', 'echo "$MAT_PUBLIC_URL"; curl -s -o /dev/null -w "%{http_code}" "${MATIDENTITY_AUTHORITY%/}/.well-known/openid-configuration"').split('\n');
    publicUrl = seen[0].trim();
    expectTrue(/^https?:\/\//.test(publicUrl), 'it knows its public address: ' + publicUrl);
    expectEqual(seen[1].trim(), '200', 'MatIdentity\'s discovery at its public address, from the container');
  });
  if (!appId) {
    return;
  }

  await check('vaultwarden: its page says how it opens, and warns without https', async () => {
    await page.goto(BASE + '/Apps/Details?id=' + appId);
    const http = publicUrl.startsWith('http://');
    expectEqual(await page.locator('[data-https-missing]').count(), http ? 1 : 0, 'the warning of an app that needs https');
    const window = (await page.locator('[data-window-fact]').innerText()).replace(/\s+/g, ' ');
    const secure = new URL(BASE).protocol === 'https:' || /^(localhost|127\.0\.0\.1|\[::1\])$/.test(new URL(BASE).hostname);
    expectTrue(secure ? /Opens in the window/.test(window) : /Opens in a new tab/.test(window), 'the window: ' + window);
  });

  await check('vaultwarden: the API of the Bitwarden apps, the notifications and the admin page with its token', async () => {
    const out = docker('exec', container, 'sh', '-c', [
      'B=http://localhost:80',
      'echo "config $(curl -s $B/api/config | grep -c \\"vault\\":\\"$MAT_PUBLIC_URL\\")"',
      'echo "token $(curl -s -o /dev/null -w %{http_code} -X POST $B/identity/connect/token -d "grant_type=password&username=nobody@example.com&password=x&scope=api%20offline_access&client_id=desktop&deviceType=7&deviceIdentifier=e2e&deviceName=e2e")"',
      'echo "hub $(curl -s -o /dev/null -w %{http_code} -H "Connection: Upgrade" -H "Upgrade: websocket" -H "Sec-WebSocket-Version: 13" -H "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==" "$B/notifications/anonymous-hub?token=x")"',
      'echo "admin $(curl -s -c /tmp/e2e -o /dev/null -w %{http_code} -X POST --data-urlencode "token=$ADMIN_TOKEN" $B/admin)"',
      `echo "mail $(curl -s -b /tmp/e2e -o /dev/null -w %{http_code} -X POST -H "Content-Type: application/json" -d '{"email":"${email}"}' $B/admin/test/smtp)"`,
      'rm -f /tmp/e2e',
    ].join('; '));
    const said = Object.fromEntries(out.trim().split('\n').map(l => l.split(' ')));
    expectEqual(said.config, '1', 'the vault of /api/config is its public address');
    expectEqual(said.token, '400', 'the token endpoint answers (a wrong password)');
    expectEqual(said.hub, '101', 'the notifications hub takes a WebSocket');
    expectEqual(said.admin, '200', 'the admin page takes the generated token');
    expectEqual(said.mail, '200', 'the test mail is sent through MatSMTP');
    const smtp = containerOf('matsmtp');
    const spooled = docker('exec', smtp, 'sh', '-c', `grep -rl "${email}" /data/spool | head -1 | xargs -r grep -m1 "^Subject:"`);
    expectTrue(/Vaultwarden SMTP Test/.test(spooled), 'MatSMTP took the mail: ' + spooled.trim());
  });

  await check('vaultwarden: a person invited in People confirms the address by the link of the invitation and is given Vaultwarden', async () => {
    await page.goto(BASE + '/People/Edit');
    await page.fill('#Input_DisplayName', 'E2E Vaultwarden');
    await page.fill('#Input_UserName', name);
    await page.fill('#Input_Email', email);
    // the invitation is the default choice of a new person
    expectTrue(await page.isChecked('#password-invite'), 'an invitation is the default');
    await Promise.all([page.waitForURL(/\/People\/Person\?id=/), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
    subject = new URL(page.url()).searchParams.get('id');
    const smtp = containerOf('matsmtp');
    let link = null;
    for (let i = 0; i < 20 && !link; i++) {
      const mail = docker('exec', smtp, 'sh', '-c', `grep -rl "To:.*${email}" /data/spool | head -1 | xargs -r cat`).replace(/=\r?\n/g, '');
      link = (mail.match(/https?:\/\/\S+\/Account\/Reset\?\S+/) || [])[0] || null;
      if (!link) {
        await page.waitForTimeout(1000);
      }
    }
    expectTrue(!!link, 'the invitation reached MatSMTP');
    const ctx = await browser.newContext();
    const invited = await ctx.newPage();
    await invited.goto(link);
    await invited.locator('input[type=password]').nth(0).fill(password);
    await invited.locator('input[type=password]').nth(1).fill(password);
    await Promise.all([invited.waitForURL(/passwordSet/), invited.locator('button[type=submit]').first().click()]);
    await ctx.close();
    await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject));
    expectEqual(await page.locator('[data-email-unconfirmed]').count(), 0, 'the address counts as confirmed now');
    await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject) + '&tab=apps');
    const give = page.locator('table.mat-table tbody tr', { hasText: 'Vaultwarden' }).locator('a[href*="/People/Access"]').first();
    await Promise.all([page.waitForURL(/\/People\/Access/), give.click()]);
    await giveOn(page);
    await Promise.all([page.waitForURL(u => u.pathname !== '/People/Access'), page.click('form.mat-form button[type=submit]')]);
  });

  // The web vault refuses every address that is not https. Without a domain MatOS serves the app over http: the browser then sees https at the same host and port,
  // and the requests go to the app over http, as a domain would serve it (MatIdentity and the app see the real address).
  async function vaultContext() {
    const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 }, locale: 'en-GB' });
    const origin = new URL(publicUrl).origin;
    if (!origin.startsWith('http://')) {
      return { ctx, vault: origin, plain: null };
    }

    const secure = origin.replace(/^http:/, 'https:');
    const down = t => t.split(secure).join(origin).split(encodeURIComponent(secure)).join(encodeURIComponent(origin));
    const up = t => t.split(origin).join(secure).split(encodeURIComponent(origin)).join(encodeURIComponent(secure));
    await ctx.route(u => u.origin === origin, route => route.fulfill({ status: 302, headers: { location: up(route.request().url()) } }));
    await ctx.route(u => u.origin === secure, async route => {
      const request = route.request();
      const headers = { ...request.headers() };
      if (headers.origin) { headers.origin = origin; }
      if (headers.referer) { headers.referer = down(headers.referer); }
      const body = request.postData();
      const response = await route.fetch({ url: down(request.url()), headers, postData: body == null ? undefined : down(body), maxRedirects: 0 });
      const answer = { ...response.headers() };
      if (answer.location && answer.location.startsWith(origin)) { answer.location = secure + answer.location.slice(origin.length); }
      let content = await response.body();
      if (/json|html|javascript|text/.test(answer['content-type'] || '')) { content = Buffer.from(up(content.toString('utf8'))); delete answer['content-length']; }
      await route.fulfill({ status: response.status(), headers: answer, body: content });
    });
    return { ctx, vault: secure, plain: origin };
  }

  async function singleSignOn(vault, plain, p) {
    await p.goto(vault + '/');
    await p.locator('input[type=email]:visible').first().fill(email);
    await p.getByRole('button', { name: /single sign-on/i }).click();
    await p.waitForURL(u => u.origin !== vault, { waitUntil: 'commit', timeout: 20000 });
    await p.locator('input[type=email], input[name*="user" i], input[name*="mail" i]').first().fill(email);
    await p.locator('input[type=password]').first().fill(password);
    await p.locator('button[type=submit]').first().click();
    await p.waitForURL(u => u.origin === vault || u.origin === plain, { timeout: 20000 });
    if (plain && p.url().startsWith(plain)) {
      // the redirect of MatIdentity is followed by the browser itself: on to the same page as https
      await p.goto(vault + p.url().slice(plain.length));
    }
  }

  await check('vaultwarden: the person signs in through the single sign-on, sets a master password and has a vault', async () => {
    const { ctx, vault, plain } = await vaultContext();
    const p = await ctx.newPage();
    await singleSignOn(vault, plain, p);
    await p.waitForURL(/set-initial-password/, { timeout: 30000 });
    const fields = p.locator('input[type=password]:visible');
    await fields.nth(0).fill(master);
    await fields.nth(1).fill(master);
    const breach = p.getByRole('checkbox', { name: /breach/i });
    if (await breach.count()) { await breach.uncheck(); }
    await p.getByRole('button', { name: /create account/i }).click();
    await p.waitForURL(u => !/set-initial-password|login/.test(u.hash), { timeout: 30000 });
    await ctx.close();
  });

  await check('vaultwarden: in a second browser the single sign-on leads to the lock, and the master password opens the vault', async () => {
    const { ctx, vault, plain } = await vaultContext();
    const p = await ctx.newPage();
    await singleSignOn(vault, plain, p);
    await p.waitForURL(/#\/lock/, { timeout: 30000 });
    await p.locator('input[type=password]:visible').first().fill(master);
    await p.getByRole('button', { name: /unlock/i }).first().click();
    await p.waitForURL(u => !/#\/(lock|login)/.test(u.hash), { timeout: 30000 });
    await ctx.close();
  });

  await check('vaultwarden: the person and the app with its data are removed, and nothing of it is left', async () => {
    if (subject) {
      await page.goto(BASE + '/People/Edit?id=' + encodeURIComponent(subject));
      await page.click('button[formaction*="handler=Delete"]');
      await page.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
      await page.waitForURL(u => !u.pathname.startsWith('/People/Edit'));
    }
    await page.goto(BASE + '/Apps/Uninstall?id=' + appId);
    await page.check('#DeleteData');
    if (await page.locator('#BackupFirst').count() === 1) { await page.uncheck('#BackupFirst'); }
    await page.click('form.mat-form button[type=submit]');
    await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
    await page.waitForURL(/\/Jobs\/Details/);
    const log = await jobEnds(page);
    expectTrue(/no longer uses identity\.oidc/.test(log) && /no longer uses mail\.smtp/.test(log), 'its client in MatIdentity and its sender in MatSMTP go: ' + log.split('\n').slice(0, 4).join(' | '));
    expectTrue(!containerOf('vaultwarden'), 'no container is left');
    const volumes = docker('volume', 'ls', '-q', '--filter', 'label=com.docker.compose.project').split('\n').filter(v => /-vaultwarden_vaultwarden-data$/.test(v));
    expectEqual(volumes, [], 'its volume is gone');
  });
}

// The nodes: the list, adding one with its key, the test, (with a real node) an app installed there, seen in the Task Manager, moved here and removed, then the node removed.
// MATOS_E2E_ONLY=nodes runs only this section.
async function nodes(page) {
  const real = (process.env.MATOS_E2E_NODE || '').split(':');
  const host = real[0] || '192.0.2.10';
  // a name of its own per run: MatDock is shared, and a node of an earlier run that stopped in the middle would make "exists already" (swept below anyway)
  const name = 'e2e-node-' + Date.now().toString(36);
  let nodeUrl = null;

  await check('nodes: this machine first, adding one checks the form and shows the key with the line for the VM', async () => {
    if (await page.goto(BASE + '/Settings/Nodes').then(() => page.locator('a[href="/Settings/NodeAdd"]').count()) > 0) {
      await removeLeftovers(page, '/Settings/Nodes', 'data-node', 'e2e-node', 'form[action*="handler=Remove"] button', /\/Settings\/Nodes$/);
    }

    await page.goto(BASE + '/Settings/Nodes');
    expectEqual(await page.locator('[data-nodes] .mat-item').first().innerText().then(t => t.includes('This machine')), true, 'this machine is the first node');
    if (await page.locator('a[href="/Settings/NodeAdd"]').count() === 0) {
      // MatDock missing or too old: the page says why and offers nothing it cannot do.
      expectEqual(await page.locator('.mat-alert--warn').count(), 1, 'the page says why nodes cannot be used now');
      return;
    }

    await page.goto(BASE + '/Settings/NodeAdd');
    await page.fill('#Input_Port', '');
    await page.click('form.mat-form button[type=submit]');
    expectTrue(await page.locator('#Input_Name').evaluate(el => el.getAttribute('aria-invalid') === 'true'), 'the browser marks the empty name');
    await page.fill('#Input_Name', 'local');
    await page.fill('#Input_Host', 'http://' + host);
    await page.fill('#Input_Port', real[1] || '22');
    await page.fill('#Input_User', real[2] || 'docker');
    await page.click('form.mat-form button[type=submit]');
    await page.waitForLoadState('networkidle');
    const summary = await page.locator('[data-validation-summary]').innerText();
    expectTrue(/name of this machine/.test(summary) && /without http/.test(summary), 'the server says what is wrong: ' + summary);

    await page.fill('#Input_Name', name);
    await page.fill('#Input_Host', host);
    await submitTo(page, /\/Settings\/Node\?id=\d+/, () => page.click('form.mat-form button[type=submit]'), 90000);
    nodeUrl = page.url();
    const line = await page.locator('[data-node-line]').innerText();
    expectTrue(line.includes('authorized_keys') && line.includes('ssh-rsa '), 'the line puts the key into the authorized keys: ' + line);
    expectEqual(await page.locator('[data-copy]').count() >= 2, true, 'the line and the key can be copied');
    expectTrue(!(await page.content()).includes('PRIVATE KEY'), 'no private key on the page');
  });
  if (!nodeUrl) {
    // added, but its page was not reached: it goes all the same, so that the next run does not find it
    try { await removeLeftovers(page, '/Settings/Nodes', 'data-node', name, 'form[action*="handler=Remove"] button', /\/Settings\/Nodes$/); } catch (e) { console.log('        cleanup: ' + e.message.split('\n')[0]); }
    return;
  }

  await check('nodes: the test of a node says whether MatDock reaches it', async () => {
    if (process.env.MATOS_E2E_NODE_CONTAINER) {
      const key = (await page.locator('[data-node-line]').innerText()).match(/'([^']+)'/)[1];
      execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c', `mkdir -p /root/.ssh && echo '${key}' >> /root/.ssh/authorized_keys && chmod 600 /root/.ssh/authorized_keys`]);
    }

    await Promise.all([page.waitForLoadState('networkidle'), page.click('form[action*="handler=Test"] button')]);
    expectEqual(await page.locator('[data-node-test]').count(), 1, 'the test answers');
    const ok = await page.locator('[data-node-test].mat-alert--success').count() === 1;
    expectEqual(ok, real[0] !== '' && !!process.env.MATOS_E2E_NODE_CONTAINER, 'the test result: ' + await page.locator('[data-node-test]').innerText());
    if (ok) {
      expectEqual((await page.locator('[data-node-state]').innerText()).trim(), 'Online', 'the node is online');
    }
  });

  const nodeId = new URL(nodeUrl).searchParams.get('id');
  const appId = process.env.MATOS_E2E_NODE_APP;
  if (real[0] && process.env.MATOS_E2E_NODE_CONTAINER && appId) {
    let app = null;
    await check('nodes: an app is installed on the node, runs there and the Task Manager shows it on the tab of the node', async () => {
      await page.goto(BASE + '/Store/Install?id=' + appId);
      // docs/ARCHITECTURE.md "Nodes": Where it runs comes first in Before you install; another computer draws the form again with its volumes.
      expectTrue(await page.locator('[data-install-where] #install-node option', { hasText: name }).count() === 1, 'the form offers the node before its data');
      expectTrue(!(await page.locator('[data-install-where-show]').isVisible()), 'the script changes it on the choice, no button needed');
      await Promise.all([page.waitForNavigation(), page.selectOption('#install-node', nodeId)]);
      expectEqual(await page.locator('#install-node').inputValue(), nodeId, 'the node stays chosen');
      if (await page.locator('[data-storage-summary]').count() > 0) {
        expectTrue((await page.locator('[data-storage-summary]').innerText()).includes(name), 'its data is said to be on the node: ' + await page.locator('[data-storage-summary]').innerText());
      }
      if (await page.locator('[data-networks]').count() > 0) {
        expectEqual(await page.locator('[data-networks-node]').count(), 1, 'the networks are those of the node');
      }
      await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('button.mv-storepage__install:not([disabled])').first().click()]);
      const log = await jobEnds(page);
      app = await page.locator('a[href^="/Apps/Details?id="]').first().getAttribute('href');
      expectTrue(log.includes('It runs on the node ' + name), 'the log names the node');
      const running = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'ps', '--format', '{{.Names}}']).toString();
      expectTrue(running.includes('-' + appId + '-'), 'its container runs on the node: ' + running);

      await page.goto(BASE + app);
      expectTrue((await page.locator('[data-runs-on]').innerText()).includes(name), 'the app page says where it runs');

      await page.goto(BASE + '/Tasks?node=' + nodeId);
      expectEqual(await page.locator('.mat-tabs [aria-current="page"]').filter({ hasText: name }).count(), 1, 'the tab of the node is active');
      expectTrue(await page.locator('main').innerText().then(t => t.includes(name)), 'the page names the node');
      await page.waitForSelector('[data-group]', { timeout: 30000 });
      const live = await page.evaluate(async n => (await fetch('/Tasks?handler=Live&node=' + n)).status, nodeId);
      expectEqual(live, 200, 'the live answer of the node');
    });

    // docs/ARCHITECTURE.md "Nodes", "The file manager": Files has a place per computer; on the node it shows the app's volume there, a file goes up and comes back
    // (and lies on the node, not here), and the tab Storage of the app asks the node for its volume and its size.
    await check('nodes: Files shows the node and the volume of the app there, a file is uploaded and read back, and the tab Storage has its size', async () => {
      expectTrue(!!app, 'the app was installed');
      await page.goto(BASE + '/Files');
      if (await page.locator('[data-fm]').count() === 0) {
        throw new Error('Files is not drawn (MatDock without the file manager?): ' + (await page.locator('main').innerText()).slice(0, 200));
      }
      const place = page.locator(`[data-fm-computers] a[data-fm-computer="${nodeId}"]`);
      expectEqual(await place.count(), 1, 'Files has a place for the node');
      expectTrue((await place.innerText()).includes(name), 'named after the node');
      expectEqual(await page.locator('[data-fm-computers] a[data-fm-computer=""][aria-current="page"]').count(), 1, 'this machine is first and shown');

      await Promise.all([page.waitForURL(u => u.searchParams.get('node') === nodeId), place.click()]);
      expectEqual(await page.locator(`[data-fm][data-node="${nodeId}"]`).count(), 1, 'the page shows the node');
      const volume = await page.locator('[data-fm-by="apps"] [data-fm-place]').evaluateAll((b, id) => b.map(x => x.getAttribute('data-fm-open-volume')).find(v => v.includes('-' + id + '_')), appId);
      expectTrue(!!volume, 'the volume of the app on the node is a place');

      const text = 'on the node ' + Date.now();
      const answer = await page.evaluate(async ({ v, n, t }) => {
        const token = document.querySelector('[data-fm-token] input[name="__RequestVerificationToken"]').value;
        const body = new TextEncoder().encode(t);
        const put = await fetch(`/api/files/upload?volume=${encodeURIComponent(v)}&path=e2e-node.txt&offset=0&total=${body.length}&overwrite=true&node=${n}`,
          { method: 'PUT', headers: { RequestVerificationToken: token }, body });
        const back = await fetch(`/api/files/file?volume=${encodeURIComponent(v)}&path=e2e-node.txt&node=${n}`);
        const list = await (await fetch(`/api/files/list?volume=${encodeURIComponent(v)}&path=&node=${n}`)).json();
        const here = await fetch(`/api/files/file?volume=${encodeURIComponent(v)}&path=e2e-node.txt`);
        return { put: put.status, back: await back.text(), listed: list.entries.some(e => e.name === 'e2e-node.txt'), here: here.status };
      }, { v: volume, n: nodeId, t: text });
      expectEqual(answer.put, 200, 'the upload is taken');
      expectEqual(answer.back, text, 'the file is read back from the node');
      expectTrue(answer.listed, 'the folder of the node lists it');
      expectTrue(answer.here !== 200, 'this machine has no such file: ' + answer.here);
      const onNode = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'run', '--rm', '-v', volume + ':/d', 'alpine', 'cat', '/d/e2e-node.txt']).toString();
      expectEqual(onNode, text, 'the file lies in the volume on the node');

      // the folder in the page itself, through its address
      await page.goto(BASE + `/Files?volume=${encodeURIComponent(volume)}&node=${nodeId}`);
      await page.waitForSelector('[data-fm-item]', { timeout: 30000 });
      expectTrue(await page.locator('[data-fm-item]', { hasText: 'e2e-node.txt' }).count() > 0, 'the explorer shows the file');
      expectTrue((await page.locator('[data-fm-crumbs]').innerText()).includes(name), 'the path starts with the node');

      await page.goto(BASE + app + '&tab=storage');
      const row = page.locator('[data-app-storage] tbody tr').first();
      expectEqual(await row.count(), 1, 'the tab Storage lists its volume');
      expectTrue(!(await row.innerText()).includes('Not made yet'), 'its volume is found on the node: ' + await row.innerText());
      const size = (await row.locator('td[data-label="Size"]').innerText()).trim();
      expectTrue(size !== '–' && /\d/.test(size), 'it has a size: ' + size);
      expectTrue((await row.locator('td[data-label="Where"] a').getAttribute('href')).includes('node=' + nodeId), 'its page is on the node');

      const removed = await page.evaluate(async ({ v, n }) => {
        // the page of the app has no token of Files: Files gives one
        const html = await (await fetch('/Files?node=' + n)).text();
        const token = new DOMParser().parseFromString(html, 'text/html').querySelector('[data-fm-token] input[name="__RequestVerificationToken"]').value;
        return (await fetch(`/api/files/delete?node=${n}`, { method: 'POST', headers: { RequestVerificationToken: token, 'Content-Type': 'application/json' },
          body: JSON.stringify({ volume: v, paths: ['e2e-node.txt'], forever: true }) })).status;
      }, { v: volume, n: nodeId });
      expectEqual(removed, 200, 'the file is deleted again');
    });

    // docs/ARCHITECTURE.md "The file manager": Copy to and Move to another computer, as a job that carries the bytes.
    await check('nodes: a file of the node is copied to this machine and moved back, each as a job', async () => {
      expectTrue(!!app, 'the app was installed');
      const volume = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c', `docker volume ls -q | grep -- '-${appId}_' | head -1`]).toString().trim();
      execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'run', '--rm', '-v', volume + ':/d', 'alpine', 'sh', '-c', 'mkdir -p /d/e2e-across && echo across > /d/e2e-across/a.txt && head -c 20000000 /dev/urandom > /d/e2e-across/big.bin']);
      const here = 'e2e-across-' + Date.now().toString(36);
      execFileSync('docker', ['volume', 'create', here]);
      try {
        await page.goto(BASE + '/Files?node=' + nodeId);
        const transfer = (body, n) => page.evaluate(async ({ b, n }) => {
          const token = document.querySelector('[data-fm-token] input[name="__RequestVerificationToken"]').value;
          const r = await fetch('/api/files/transfer' + (n ? '?node=' + n : ''), { method: 'POST', headers: { RequestVerificationToken: token, 'Content-Type': 'application/json' }, body: JSON.stringify(b) });
          return { status: r.status, json: await r.json() };
        }, { b: body, n });
        const copied = await transfer({ items: [{ volume, path: 'e2e-across' }], toVolume: here, toFolder: '', move: false, toNode: '0' }, nodeId);
        expectEqual(copied.status, 200, 'the copy is taken: ' + JSON.stringify(copied.json));
        expectTrue(!!copied.json.job, 'to another computer it is a job');
        await page.goto(BASE + '/Jobs/Details?id=' + copied.json.job);
        const log = await jobEnds(page);
        expectTrue(/2 files \(19\.1 MB\) went to the other computer/.test(log), 'the log counts what went: ' + log.split('\n').filter(Boolean).slice(-3).join(' | '));
        const sums = c => execFileSync('docker', c).toString().trim();
        const there = sums(['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'run', '--rm', '-v', volume + ':/d', 'alpine', 'sh', '-c', 'cd /d/e2e-across && cat a.txt && md5sum big.bin']);
        expectEqual(sums(['run', '--rm', '-v', here + ':/d', 'alpine', 'sh', '-c', 'cd /d/e2e-across && cat a.txt && md5sum big.bin']), there, 'the folder arrived here byte for byte');

        await page.goto(BASE + '/Files');
        const moved = await transfer({ items: [{ volume: here, path: 'e2e-across' }], toVolume: volume, toFolder: '', move: true, toNode: nodeId });
        expectTrue(!!moved.json.job, 'the move back is a job: ' + JSON.stringify(moved.json));
        await page.goto(BASE + '/Jobs/Details?id=' + moved.json.job);
        await jobEnds(page);
        expectEqual(sums(['run', '--rm', '-v', here + ':/d', 'alpine', 'sh', '-c', 'ls /d']), '', 'the move left nothing here');
        const back = sums(['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'run', '--rm', '-v', volume + ':/d', 'alpine', 'sh', '-c', 'ls /d']);
        expectTrue(/e2e-across \(2\)|e2e-across-2|e2e-across\s*\(/.test(back) || back.split('\n').filter(l => l.startsWith('e2e-across')).length === 2, 'a taken name gets a free one on the node: ' + back);

        // the dialog Copy to lists the computers
        await page.goto(BASE + '/Files?node=' + nodeId);
        expectTrue((await page.locator('[data-fm-target-computer]').innerText()).includes('Every computer'), 'the dialog says it offers every computer');
      } finally {
        execFileSync('docker', ['volume', 'rm', '-f', here]);
        execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'run', '--rm', '-v', volume + ':/d', 'alpine', 'sh', '-c', 'rm -rf /d/e2e-across*']);
      }
    });

    // docs/ARCHITECTURE.md "Networks", "Nodes": the networks of its choice on its node; All apps is the network matos there, Only the system its own.
    await check('nodes: the app is on the networks of its node, and Only the system gives it its own there', async () => {
      expectTrue(!!app, 'the app was installed');
      const id = new URL(BASE + app).searchParams.get('id');
      const container = () => execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c', `docker ps --format '{{.Names}}' | grep -- '-${appId}-' | head -1`]).toString().trim();
      const networksOf = () => execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'inspect', container(), '--format', '{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{end}}']).toString().trim().split(' ');
      await page.goto(BASE + app + '&tab=network');
      expectEqual(await page.locator('[data-network-node]').count(), 1, 'the tab says these are networks of the node');
      if (await page.locator('[data-network-form]').count() === 0) {
        return; // MatDock without networks (apiVersion 14): nothing to choose
      }
      expectTrue(networksOf().some(n => /^(matos|mattiverse)$/.test(n)), 'it is on All apps of the node: ' + networksOf().join(', '));
      await page.locator('[data-network-form] [data-network="all"]').setChecked(false, { force: true });
      await page.locator('[data-network-form] [data-network="own"]').setChecked(true, { force: true });
      await page.click('[data-network-form] button[type=submit]');
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await page.waitForURL(/\/Jobs\/Details/);
      await jobEnds(page);
      const now = networksOf();
      expectTrue(now.some(n => n.endsWith('-own-' + appId)) && !now.some(n => /^(matos|mattiverse)$/.test(n)), 'it is on its own network of the node only: ' + now.join(', '));
      await page.goto(BASE + app + '&tab=network');
      expectEqual(await page.locator('[data-network-not-applied]').count(), 0, 'the tab says nothing is waiting');
      void id;
    });

    // docs/ARCHITECTURE.md "Nodes": an app on a node that sends mail gets MatSMTP at the address of this machine, port 2025, which listens there now.
    await check('nodes: an app of the node that sends mail reaches MatSMTP at the address of this machine', async () => {
      expectTrue(!!app, 'the app was installed');
      const env = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c', `c=$(docker ps --format '{{.Names}}' | grep -- '-${appId}-' | head -1); docker exec "$c" env`]).toString();
      if (!/^MATSMTP_HOST=/m.test(env)) {
        return; // the app does not send mail (or MatSMTP is not installed)
      }
      const host = env.match(/^MATSMTP_HOST=(.*)$/m)[1];
      expectTrue(!/matsmtp/.test(host), 'the host is this machine, not a container of the shared network: ' + host);
      expectTrue(/^MATSMTP_PORT=2025$/m.test(env) && /^MATSMTP_USERNAME=.+/m.test(env), 'the relay port and its relay user');
      const published = execFileSync('docker', ['ps', '--format', '{{.Names}} {{.Ports}}']).toString().split('\n').find(l => /matsmtp-matsmtp /.test(l)) || '';
      expectTrue(/0\.0\.0\.0:2025->2025/.test(published), 'MatSMTP listens on port 2025 of this machine now: ' + published);
      // The relay answers on the node and takes the sign-in of the app's relay user. MATOS_E2E_THIS_HOST reaches this machine where the name of the settings does
      // not resolve on the test node (host.docker.internal on Docker Desktop); a real node of the LAN resolves it. The script is written into the app's container.
      const to = process.env.MATOS_E2E_THIS_HOST || '$MATSMTP_HOST';
      const script = [
        'a=$(printf "\\0%s\\0%s" "$MATSMTP_USERNAME" "$MATSMTP_PASSWORD" | base64 | tr -d "\\n")',
        `(sleep 1; printf "EHLO node\\r\\n"; sleep 1; printf "AUTH PLAIN %s\\r\\n" "$a"; sleep 2; printf "QUIT\\r\\n") | nc -w 8 ${to} 2025`,
      ].join('\n');
      const container = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c', `docker ps --format '{{.Names}}' | grep -- '-${appId}-' | head -1`]).toString().trim();
      execFileSync('docker', ['exec', '-i', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'exec', '-i', container, 'sh', '-c', 'cat > /tmp/relay.sh'], { input: script });
      let talk = '';
      try {
        talk = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'exec', container, 'sh', '/tmp/relay.sh']).toString();
      } catch (e) {
        talk = (e.stdout || '').toString();
      }
      expectTrue(/^220 /m.test(talk), 'the relay answers from the node: ' + talk.split('\n')[0]);
      expectTrue(/^235 /m.test(talk), 'the relay user of the app signs in from the node: ' + talk.split('\n').filter(l => /^[2-5]\d\d /.test(l)).join(' | '));
    });

    await check('nodes: the app moves to this machine with its data and the copy on the node goes', async () => {
      expectTrue(!!app, 'the app was installed');
      const id = new URL(BASE + app).searchParams.get('id');
      // something of the app's own in a volume, to find again after the move (the first volume of its stack)
      // its name, so the same volume is read back here (docker run with another name would make a new, empty one)
      const volume = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'sh', '-c',
        `v=$(docker volume ls -q | grep -- '-${appId}_' | head -1); [ -n "$v" ] && docker run --rm -v "$v":/d alpine sh -c 'echo moved > /d/e2e-move.txt' >/dev/null 2>&1 && echo "$v" || true`]).toString().trim();
      expectTrue(volume.length > 0, 'the app has a volume on the node');
      await page.goto(BASE + '/Apps/Move?id=' + id);
      await page.selectOption('#move-to', '0');
      await page.click('form.mat-form button[type=submit]');
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await page.waitForURL(/\/Jobs\/Details/);
      await jobEnds(page, 10);
      const onNode = execFileSync('docker', ['exec', process.env.MATOS_E2E_NODE_CONTAINER, 'docker', 'ps', '-a', '--format', '{{.Names}}']).toString();
      expectTrue(!onNode.includes('-' + appId + '-'), 'nothing of the app is left on the node: ' + onNode);
      const here = execFileSync('docker', ['ps', '--format', '{{.Names}}']).toString();
      expectTrue(here.split('\n').some(n => n.includes('-' + appId + '-')), 'it runs on this machine');
      expectTrue(execFileSync('docker', ['volume', 'ls', '-q']).toString().split('\n').includes(volume), `the volume ${volume} is on this machine now`);
      const moved = execFileSync('docker', ['run', '--rm', '-v', `${volume}:/d`, 'alpine', 'sh', '-c', 'cat /d/e2e-move.txt 2>/dev/null || true']).toString().trim();
      expectEqual(moved, 'moved', 'the data came along');
      await page.goto(BASE + app);
      expectTrue((await page.locator('[data-runs-on]').innerText()).includes('This machine'), 'the app page says it runs here now');
    });

    await check('nodes: the moved app is uninstalled again', async () => {
      const id = new URL(BASE + app).searchParams.get('id');
      await page.goto(BASE + '/Apps/Uninstall?id=' + id);
      await page.check('#DeleteData');
      if (await page.locator('#BackupFirst').count() === 1) { await page.uncheck('#BackupFirst'); }
      await page.click('form.mat-form button[type=submit]');
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await page.waitForURL(/\/Jobs\/Details/);
      await jobEnds(page);
      // its data goes too, also the volume MatDock restored when it moved
      const volumes = execFileSync('docker', ['volume', 'ls', '-q']).toString();
      expectTrue(!volumes.split('\n').some(v => v.includes('-' + appId + '_')), 'no volume of the app is left: ' + volumes.split('\n').filter(v => v.includes(appId)).join(', '));
    });
  }

  await check('nodes: removing a node asks first, and it is gone', async () => {
    await page.goto(nodeUrl);
    await page.click('form[action*="handler=Remove"] button');
    expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
    await Promise.all([page.waitForURL(/\/Settings\/Nodes$/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    expectEqual(await page.locator(`[data-node="${name}"]`).count(), 0, 'the node is gone');
  });
}

// Volumes and the file explorer (docs/ARCHITECTURE.md "Volumes and the file explorer"): a volume of MatOS on this machine, its files (a folder, an upload, the previews,
// a download, rename, move, delete), paths that would leave the volume (also through a link), and with a test share (MATOS_E2E_SMB=host:share:user:password, e.g. a
// dperson/samba container) an SMB volume: tested, saved, its password not rendered back, an app's data folder on it (MATOS_E2E_FOLDER_APP: a catalog entry with
// `folders`) whose files show up in the explorer, removal refused while in use. Everything it makes is removed. Docker on this machine is used to plant a link.
async function volumes(page) {
  await page.goto(BASE + '/Volumes');
  if (await page.locator('.mat-empty__title', { hasText: 'cannot be shown' }).count() > 0) {
    await check('volumes: the page says MatDock is not up to date (apiVersion 9 needed), nothing else', async () => {
      expectEqual(await page.locator('table.mat-table').count(), 0, 'no list');
    });
    return;
  }

  const local = 'e2e-local';
  const filesOf = (volume, path = '') => `${BASE}/Files?volume=${volume}${path ? '&path=' + encodeURIComponent(path) : ''}`;
  const toast = async () => (await page.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | ');

  await check('volumes: a volume on this machine is made and listed as your own', async () => {
    await page.goto(BASE + '/Volumes/Edit');
    await page.fill('#Input_Name', 'Not Valid!');
    await page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])');
    expectTrue(page.url().includes('/Volumes/Edit'), 'a wrong name stays on the form');
    await page.fill('#Input_Name', local);
    await page.selectOption('#Input_Kind', 'Local');
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])')]);
    const row = page.locator(`tr[data-volume="${local}"]`);
    expectEqual(await row.count(), 1, 'the volume is listed');
    expectTrue((await row.innerText()).includes('Your own'), 'it is marked as your own');
    expectTrue((await row.innerText()).includes('On this machine'), 'its kind');
  });

  // The file manager needs MatDock with apiVersion 11: an older one gets a page that says so, and the checks of the files wait for it.
  await page.goto(filesOf(local));
  if (await page.locator('.mat-empty__title', { hasText: 'cannot be shown' }).count() > 0) {
    await check('files: the file manager says MatDock is not up to date (apiVersion 11 needed), nothing else', async () => {
      expectEqual(await page.locator('[data-fm]').count(), 0, 'no file manager');
    });
    await page.goto(`${BASE}/Volumes/Edit?name=${local}`);
    await page.click('form.mat-form button.mat-btn--danger');
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    return;
  }

  // The file manager (docs/ARCHITECTURE.md "The file manager"): js/files.js over /api/files; the checks click and type where a person would, and read the
  // answers of the API where they make sure of what happened.
  // Through Playwright's own requests (the cookie of the page, its anti-forgery token): an answer that is meant to be a refusal is no error in the browser's console.
  const api = async (path, body) => {
    const token = await page.evaluate(() => { const t = document.querySelector('[data-fm-token] input, input[name="__RequestVerificationToken"]'); return t ? t.value : ''; });
    const r = body === undefined
      ? await page.request.get(BASE + path)
      : await page.request.post(BASE + path, { headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, data: JSON.stringify(body) });
    const text = await r.text();
    try { return { status: r.status(), ...JSON.parse(text) }; } catch (e) { return { status: r.status(), text }; }
  };
  const shown = async () => {
    await page.waitForFunction(() => {
      const s = document.querySelector('[data-fm-status]');
      return s && s.textContent && s.textContent.indexOf('Loading') < 0 && document.querySelector('[data-fm-list]').getAttribute('aria-busy') === 'false';
    }, null, { timeout: 30000 });
  };
  const row = name => page.locator('[data-fm-item]', { has: page.locator('.mv-fm__label', { hasText: new RegExp('^' + name.replace(/[.()]/g, '\\$&') + '$') }) });
  const answerPrompt = async value => {
    const d = page.locator('dialog.mat-dialog[open]');
    await d.locator('input[name=value]').fill(value);
    await d.locator('button[value=ok]').click();
  };
  const waitJobs = async () => page.waitForFunction(() => {
    const s = document.querySelector('[data-fm-status]').textContent || '';
    return !s.includes('in the background') && !/^\(\d+\/\d+\)/.test(s) && !s.startsWith('Deleting');
  }, null, { timeout: 120000 });

  const openBin = async () => {
    await page.click('[data-menu-toggle="fm-more"]');
    await page.click('#fm-more [data-fm-act="bin"]');
  };
  const crumbs = async () => (await page.locator('[data-fm-crumbs] li').allInnerTexts()).map(t => t.trim());

  await check('files: Files opens on its start, the views Apps (by compose project, the names without it) and Volumes', async () => {
    await page.goto(BASE + '/Files');
    await page.evaluate(() => { localStorage.removeItem('matos.files.by'); localStorage.removeItem('matos.files.recent'); localStorage.removeItem('matos.files.favs'); });
    await page.goto(BASE + '/Files', { waitUntil: 'networkidle' });
    expectTrue(await page.locator('[data-fm-start]').isVisible(), 'the start, not a volume');
    expectTrue(await page.locator('[data-fm-drop]').isHidden(), 'no folder is open');
    expectEqual(await crumbs(), ['Apps'], 'the path is the view');
    expectTrue(await page.locator('[data-fm-back]').isDisabled() && await page.locator('[data-fm-up]').isDisabled(), 'nothing to go back or up to');
    // Every volume in the view Apps: in the group of its compose project, its name without the project (as the API says it).
    const roots = await api('/api/files/roots');
    const list = Object.values(roots).filter(r => r && r.name);
    expectTrue(list.length > 0, 'the volumes are read');
    for (const r of list) {
      const tile = page.locator(`[data-fm-by="apps"] [data-fm-place][data-fm-open-volume="${r.name}"]`);
      expectEqual(await tile.getAttribute('data-group'), r.group, r.name + ' is in its group');
      expectEqual(await tile.getAttribute('data-short'), r.shortName, r.name + ' has its short name');
      if (r.stack && r.name.startsWith(r.stack + '_')) { expectEqual(r.shortName, r.name.slice(r.stack.length + 1), r.name + ' loses its project'); }
    }
    expectEqual(await page.locator(`[data-fm-group-section="matos"] [data-fm-open-volume="${local}"] .mv-fm__placename`).innerText(), local, 'a volume of MatOS is in the group MatOS');
    const ofApp = list.find(r => r.stack && r.name.startsWith(r.stack + '_'));
    if (ofApp) {
      expectEqual(await page.locator(`#fm-tree-apps .mat-tree__item[data-fm-volume="${ofApp.name}"] .mat-tree__label`).textContent(), ofApp.shortName, 'the sidebar shows the short name too');
    }
    // The view Volumes: every volume by its whole name; kept in this browser.
    await page.click('[data-fm-by-btn="volumes"]');
    expectTrue(await page.locator('#fm-tree-volumes').isVisible() && await page.locator('#fm-tree-apps').isHidden(), 'the sidebar lists the volumes');
    expectEqual(await page.locator('[data-fm-by="volumes"] [data-fm-place]').count(), list.length, 'every volume on the start');
    if (ofApp) { expectEqual(await page.locator(`[data-fm-by="volumes"] [data-fm-open-volume="${ofApp.name}"] .mv-fm__placename`).innerText(), ofApp.name, 'by its whole name'); }
    expectEqual(await crumbs(), ['Volumes'], 'the path says the view');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('[data-fm-by-btn="volumes"]').getAttribute('aria-pressed'), 'true', 'the view is kept');
    await page.click('[data-fm-by-btn="apps"]');
    // The search of the start keeps the places that match.
    await page.fill('[data-fm-search]', local);
    expectTrue(await page.locator(`[data-fm-by="apps"] [data-fm-open-volume="${local}"]`).isVisible(), 'the volume matches');
    expectEqual(await page.locator('[data-fm-by="apps"] [data-fm-place]:visible').count(), list.filter(r => r.name.includes(local) || r.shortName.includes(local)).length, 'only what matches');
    await page.fill('[data-fm-search]', '');
  });

  await check('files: a volume opened from the start; its path; up, back and forward; a group of the view Apps', async () => {
    await page.click(`[data-fm-by="apps"] [data-fm-open-volume="${local}"]`);
    await shown();
    expectTrue(page.url().includes('volume=' + local), 'the address says where');
    expectTrue((await page.locator('[data-fm-empty-title]').innerText()).includes('empty'), 'a new volume is empty');
    expectEqual(await crumbs(), ['Apps', 'MatOS', local], 'the path: the view, the group, the volume');
    expectEqual(await page.locator(`#fm-tree-apps .mat-tree__item[data-fm-volume="${local}"]`).getAttribute('aria-selected'), 'true', 'the sidebar marks the volume');
    await page.click('[data-menu-toggle="fm-more"]');
    expectTrue(await page.locator('#fm-more [data-fm-act="bin"]').isVisible(), 'a volume of MatOS has a bin');
    await page.keyboard.press('Escape');
    await page.click('[data-fm-up]');
    await page.waitForURL(/app=matos/);
    expectTrue(await page.locator('[data-fm-group-section="matos"]').isVisible(), 'up from a volume: its group');
    expectEqual(await page.locator('[data-fm-group-section]:visible').count(), 1, 'only that group');
    await page.click('[data-fm-back]');
    await page.waitForURL(u => u.search.includes('volume=' + local));
    await shown();
    expectEqual(await crumbs(), ['Apps', 'MatOS', local], 'back: the volume again');
    await page.click('[data-fm-forward]');
    await page.waitForURL(/app=matos/);
    await page.click('[data-fm-home]');
    await page.waitForURL(u => u.pathname === '/Files' && !u.search);
    expectTrue(await page.locator('[data-fm-start]').isVisible(), 'Start');
    await page.goto(filesOf(local));
    await shown();
  });

  await check('files: a new folder, an upload in parts with its progress, the list and the tiles', async () => {
    await page.click('[data-fm-newfolder]');
    await answerPrompt('docs');
    await row('docs').waitFor();
    await row('docs').dblclick();
    await page.waitForURL(/path=docs/);
    await shown();
    const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');
    const big = Buffer.alloc(20 * 1024 * 1024 + 123, 7);
    await page.setInputFiles('[data-fm-file]', [
      { name: 'hello.txt', mimeType: 'text/plain', buffer: Buffer.from('Hello from the e2e test\nline two\n') },
      { name: 'dot.png', mimeType: 'image/png', buffer: png },
      { name: 'big.bin', mimeType: 'application/octet-stream', buffer: big },
    ]);
    await page.waitForFunction(() => document.querySelectorAll('.mv-fm__upload.is-done').length === 3, null, { timeout: 120000 });
    await shown();
    await page.waitForFunction(() => document.querySelectorAll('[data-fm-item]').length === 3, null, { timeout: 10000 });
    const sizes = await api(`/api/files/list?volume=${local}&path=docs`);
    expectEqual(sizes.entries.find(e => e.name === 'big.bin').size, big.length, 'the file of two parts is whole');
    expectTrue(sizes.entries.every(e => !e.name.endsWith('.matos-upload')), 'no part is left over');
    expectTrue(sizes.entries.every(e => e.modified > 1700000000), 'every entry has its time');
    await page.click('[data-fm-view="grid"]');
    await page.waitForFunction(() => { const i = document.querySelector('.mv-fm__tile img'); return i && i.complete && i.naturalWidth === 1; });
    await page.click('[data-fm-view="list"]');
  });

  await check('files: the columns sort, a folder made a favourite, the recent folders on the start', async () => {
    const names = async () => (await page.locator('[data-fm-item] .mv-fm__label').allInnerTexts());
    await page.click('[data-fm-sortby="size"]');
    expectEqual(await names(), ['hello.txt', 'dot.png', 'big.bin'], 'by size, the smallest first');
    expectEqual(await page.locator('th[aria-sort="ascending"] [data-fm-sortby="size"]').count(), 1, 'the column says how it sorts');
    await page.click('[data-fm-sortby="size"]');
    expectEqual(await names(), ['big.bin', 'dot.png', 'hello.txt'], 'a second click turns it round');
    await page.click('[data-fm-sortby="name"]');
    expectEqual(await names(), ['big.bin', 'dot.png', 'hello.txt'], 'by name');
    // The icons (and a phone, where the headings are hidden) sort through the menu of the toolbar.
    await page.click('[data-fm-view="grid"]');
    const sortMenu = async sel => { await page.click('[data-menu-toggle="fm-more"]'); await page.click('#fm-more ' + sel); };
    await sortMenu('[data-fm-sort-key="size"]');
    expectEqual(await names(), ['hello.txt', 'dot.png', 'big.bin'], 'the icons by size from the menu');
    await sortMenu('[data-fm-sort-desc]');
    expectEqual(await names(), ['big.bin', 'dot.png', 'hello.txt'], 'Descending from the menu');
    await page.click('[data-menu-toggle="fm-more"]');
    expectEqual(await page.locator('#fm-more [data-fm-sort-key="size"]').getAttribute('aria-checked'), 'true', 'the menu says how it sorts');
    expectEqual(await page.locator('#fm-more [data-fm-sort-desc]').getAttribute('aria-checked'), 'true', 'and which way');
    await page.click('#fm-more [data-fm-sort-desc]');
    await sortMenu('[data-fm-sort-key="name"]');
    await page.click('[data-fm-view="list"]');
    // Copy to: every volume says whose it is (two apps may each have a "data").
    await row('dot.png').click({ button: 'right' });
    await page.locator('[data-fm-menu] [data-fm-act="copy"]').click();
    await page.locator(`#fm-target[open] .mat-tree__item[data-fm-volume="${local}"]`).waitFor();
    expectEqual((await page.locator(`#fm-target .mat-tree__item[data-fm-volume="${local}"] > .mat-tree__row .mat-tree__label`).innerText()).trim(), `MatOS › ${local}`, 'the target names its app');
    const targets = await page.locator('#fm-target .mat-tree > .mat-tree__item > .mat-tree__row .mat-tree__label').allInnerTexts();
    expectEqual(new Set(targets).size, targets.length, 'no two targets read the same: ' + targets.join(', '));
    await page.locator('#fm-target [data-dialog-close]').first().click();
    // docs as a favourite, through the menu of the folder above it
    await page.click('[data-fm-up]');
    await shown();
    await row('docs').click({ button: 'right' });
    await page.locator('[data-fm-menu] [data-fm-act="fav"]').click();
    const fav = page.locator('[data-fm-favs] [data-fm-fav]', { hasText: 'docs' });
    expectEqual(await fav.count(), 1, 'docs is in the favourites');
    await page.goto(BASE + '/Files', { waitUntil: 'networkidle' });
    expectTrue(await page.locator('[data-fm-recent] [data-fm-open-path="docs"]').isVisible(), 'docs is a recent folder on the start');
    await fav.click();
    await page.waitForURL(/path=docs/);
    await shown();
    expectEqual(await fav.getAttribute('aria-current'), 'page', 'the favourite marks where you are');
    await fav.click({ button: 'right' });
    await page.locator('[data-fm-menu-place] [data-fm-act="unfav"]').click();
    expectEqual(await page.locator('[data-fm-favs] [data-fm-fav]').count(), 0, 'removed from the favourites');
  });

  await check('files: the preview of a text and a picture, served safely, and a part of a file', async () => {
    await row('hello.txt').dblclick();
    await page.waitForFunction(() => { const t = document.querySelector('#fm-preview[open] .mv-fm__previewtext'); return t && t.textContent.includes('Hello from the e2e test'); });
    // The picture is the one before (the files are big.bin, dot.png, hello.txt); the one after the last is the first again.
    await page.click('[data-fm-preview-prev]');
    await page.locator('#fm-preview[open] .mv-fm__previewimg').waitFor();
    await page.keyboard.press('Escape');
    const raw = await page.evaluate(async url => { const r = await fetch(url); return { csp: r.headers.get('content-security-policy'), nosniff: r.headers.get('x-content-type-options'), type: r.headers.get('content-type') }; },
      `/api/files/file?volume=${local}&path=docs%2Fdot.png&inline=true`);
    expectTrue((raw.csp || '').includes('sandbox') && raw.nosniff === 'nosniff' && raw.type === 'image/png', 'a picture is served sandboxed: ' + JSON.stringify(raw));
    const text = await page.evaluate(async url => { const r = await fetch(url); return { type: r.headers.get('content-type'), disposition: r.headers.get('content-disposition') || '' }; },
      `/api/files/file?volume=${local}&path=docs%2Fhello.txt&inline=true`);
    expectTrue(text.type === 'application/octet-stream' && text.disposition.startsWith('attachment'), 'a text is never served as a page: ' + JSON.stringify(text));
    const part = await page.evaluate(async url => { const r = await fetch(url, { headers: { Range: 'bytes=10-19' } }); return { status: r.status, range: r.headers.get('content-range'), length: (await r.arrayBuffer()).byteLength }; },
      `/api/files/file?volume=${local}&path=docs%2Fbig.bin`);
    expectEqual(part.status, 206, 'a part of a file');
    expectEqual(part.range, `bytes 10-19/${20 * 1024 * 1024 + 123}`, 'its range');
    expectEqual(part.length, 10, 'its length');
  });

  await check('files: rename with F2, duplicate with Ctrl+D, the menu of a right click, search, a zip', async () => {
    await row('hello.txt').click();
    await page.keyboard.press('F2');
    await answerPrompt('greeting.txt');
    await row('greeting.txt').waitFor();
    await row('greeting.txt').click();
    await page.keyboard.press('Control+d');
    await row('greeting (2).txt').waitFor();
    await row('dot.png').click({ button: 'right' });
    expectTrue(await page.locator('[data-fm-menu]').isVisible(), 'the menu opens');
    expectTrue((await page.locator('[data-fm-menu]').innerText()).includes('Rename'), 'with its items');
    await page.keyboard.press('Escape');
    expectTrue(await page.locator('[data-fm-menu]').isHidden(), 'Escape closes it');
    await page.fill('[data-fm-search]', 'GREET');
    await page.waitForFunction(() => document.querySelector('[data-fm-status]').textContent.startsWith('Found'), null, { timeout: 30000 });
    expectEqual(await page.locator('[data-fm-item]').count(), 2, 'search finds both greetings');
    await page.locator('[data-fm-search]').press('Escape');
    await shown();
    const zip = await page.evaluate(async url => { const r = await fetch(url); const b = new Uint8Array(await r.arrayBuffer()); return { status: r.status, type: r.headers.get('content-type'), magic: b[0] === 0x50 && b[1] === 0x4b, size: b.length }; },
      `/api/files/zip?volume=${local}&path=docs%2Fdot.png&path=docs%2Fgreeting.txt`);
    expectTrue(zip.status === 200 && zip.type === 'application/zip' && zip.magic, 'a zip of two: ' + JSON.stringify(zip));
  });

  await check('files: delete into the bin, put back, empty the bin', async () => {
    await row('greeting (2).txt').click();
    await page.keyboard.press('Delete');
    await page.waitForFunction(() => ![...document.querySelectorAll('.mv-fm__label')].some(l => l.textContent === 'greeting (2).txt'), null, { timeout: 30000 });
    await openBin();
    await page.waitForFunction(() => document.querySelector('[data-fm-status]').textContent.startsWith('In the bin'), null, { timeout: 30000 });
    expectEqual(await page.locator('[data-fm-item]').count(), 1, 'it is in the bin');
    await page.locator('[data-fm-item]').first().click();
    await page.click('[data-fm-act="restore"]');
    await page.waitForFunction(() => document.querySelector('[data-fm-status]').textContent.startsWith('In the bin: 0 folders, 0 files'), null, { timeout: 30000 });
    const back = await api(`/api/files/list?volume=${local}&path=docs`);
    expectTrue(back.entries.some(e => e.name === 'greeting (2).txt'), 'it is back where it was');
    await row('greeting (2).txt').count();
    await page.goto(filesOf(local, 'docs'));
    await shown();
    await row('greeting (2).txt').click();
    await page.keyboard.press('Delete');
    await page.waitForFunction(() => ![...document.querySelectorAll('.mv-fm__label')].some(l => l.textContent === 'greeting (2).txt'), null, { timeout: 30000 });
    await openBin();
    await page.waitForFunction(() => document.querySelector('[data-fm-status]').textContent.startsWith('In the bin'), null, { timeout: 30000 });
    await page.click('[data-fm-act="emptybin"]');
    expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'emptying asks first');
    await page.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
    let bin = await api(`/api/files/bin?volume=${local}`);
    for (let i = 0; i < 60 && bin.items.length > 0; i++) { await page.waitForTimeout(1000); bin = await api(`/api/files/bin?volume=${local}`); }
    expectEqual(bin.items.length, 0, 'the bin is empty');
  });

  const other = 'e2e-other';
  await check('files: dragged onto another volume it is copied (a job); cut and paste moves', async () => {
    await page.goto(BASE + '/Volumes/Edit');
    await page.fill('#Input_Name', other);
    await page.selectOption('#Input_Kind', 'Local');
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])')]);
    await page.goto(filesOf(local, 'docs'));
    await shown();
    await row('dot.png').dragTo(page.locator(`#fm-tree-apps .mat-tree__item[data-fm-volume="${other}"][data-fm-path=""] > .mat-tree__row`));
    let copied = await api(`/api/files/list?volume=${other}&path=`);
    for (let i = 0; i < 60 && !copied.entries.some(e => e.name === 'dot.png'); i++) { await page.waitForTimeout(1000); copied = await api(`/api/files/list?volume=${other}&path=`); }
    expectTrue(copied.entries.some(e => e.name === 'dot.png'), 'the copy is in the other volume');
    expectEqual((await api(`/api/files/list?volume=${local}&path=docs`)).entries.filter(e => e.name === 'dot.png').length, 1, 'and the picture is still here');
    await row('greeting.txt').click();
    await page.keyboard.press('Control+x');
    await page.locator(`#fm-tree-apps .mat-tree__item[data-fm-volume="${local}"][data-fm-path=""] > .mat-tree__row`).click();
    await shown();
    await page.locator('[data-fm-drop]').click({ position: { x: 5, y: 5 } });
    await page.keyboard.press('Control+v');
    let top = await api(`/api/files/list?volume=${local}&path=`);
    for (let i = 0; i < 30 && !top.entries.some(e => e.name === 'greeting.txt'); i++) { await page.waitForTimeout(1000); top = await api(`/api/files/list?volume=${local}&path=`); }
    expectTrue(top.entries.some(e => e.name === 'greeting.txt'), 'it was moved to the top');
  });

  await check('files: a path never leaves the volume, not even through a link', async () => {
    for (const bad of ['..', '../..', 'docs/../../etc', 'C:/x', '.matos-bin']) {
      expectEqual((await api(`/api/files/list?volume=${local}&path=${encodeURIComponent(bad)}`)).status, 400, `the path ${bad}`);
    }

    expectEqual((await api(`/api/files/file?volume=${local}&path=${encodeURIComponent('../../etc/passwd')}`)).status, 404, 'a download outside the volume');
    expectEqual((await api('/api/files/folder', { volume: local, folder: '', name: '../x' })).status, 409, 'a name is one word');
    expectEqual((await page.request.post(BASE + '/api/files/folder', { headers: { 'Content-Type': 'application/json' }, data: '{}' })).status(), 400, 'a change needs the token of the page');

    // A link inside the volume that points out of it (planted with Docker): neither listed nor read.
    execFileSync('docker', ['run', '--rm', '-v', `${local}:/data`, 'busybox:latest', 'sh', '-c', 'ln -s /etc /data/escape && ln -s /etc/passwd /data/passwd-link && ln -s docs /data/docs-link']);
    const escape = await api(`/api/files/list?volume=${local}&path=escape`);
    expectTrue(escape.status >= 400 && !JSON.stringify(escape).includes('hostname'), 'the folder behind the link is not listed: ' + escape.status);
    const linkedAnswer = await page.request.get(`${BASE}/api/files/file?volume=${local}&path=passwd-link`);
    const linked = { status: linkedAnswer.status(), body: await linkedAnswer.text() };
    expectTrue(linked.status >= 400 && !linked.body.includes('root:x:0:0'), 'a file behind a link out of the volume is not downloaded');
    expectTrue((await api(`/api/files/list?volume=${local}&path=docs-link`)).entries.some(e => e.name === 'dot.png'), 'a link inside the volume is followed');
  });

  await check('volumes: one volume, who uses it, give it to an app; several removed at once', async () => {
    await page.goto(`${BASE}/Volumes/Details?name=${local}`);
    expectTrue((await page.locator('main').innerText()).includes('Nothing uses it'), 'nothing uses it');
    expectEqual(await page.locator('a[href^="/Volumes/Assign"]').count(), 1, 'it can be given to an app');
    await page.goto(`${BASE}/Volumes/Assign?name=${local}`);
    expectTrue(await page.locator('#assign-path').isHidden(), 'without an app nothing but the copy is asked');
    await page.goto(BASE + '/Volumes?use=unused');
    await page.locator(`tr[data-volume="${other}"] input[data-select-row]`).check();
    expectTrue(await page.locator('[data-bulk-bar]').isVisible(), 'the bar of the chosen');
    await page.locator('[data-bulk-bar] .mat-btn--danger').click();
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes' && !u.search.includes('use=')), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    expectEqual(await page.locator(`tr[data-volume="${other}"]`).count(), 0, 'removed: ' + await toast());
  });

  await check('volumes: the pages of the volumes and the file manager at 390 px and in dark mode', async () => {
    for (const [width, theme] of [[390, 'light'], [1360, 'dark']]) {
      await page.setViewportSize({ width, height: 844 });
      for (const url of [BASE + '/Volumes', BASE + '/Files', filesOf(local, 'docs'), `${BASE}/Volumes/Details?name=${local}`, `${BASE}/Volumes/Assign?name=${local}`, `${BASE}/Volumes/Edit?name=${local}`]) {
        await page.goto(url, { waitUntil: 'networkidle' });
        await page.evaluate(t => document.documentElement.setAttribute('data-theme', t), theme);
        expectEqual(await page.locator('h1').count(), 1, url + ' h1');
        const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px at ${width}`);
        expectEqual(await page.locator('[style]:not(.mat-menu):not(.mat-tree__item)').count(), 0, url + ' inline styles (the tree sets only its --mat-tree-level)');
      }
    }

    // On a phone Files is one column: the places slide in behind their button and go again when one is chosen.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(BASE + '/Files', { waitUntil: 'networkidle' });
    expectTrue(!(await page.locator('#fm-side').isVisible()), 'the places are folded away');
    await page.click('[data-fm-side]');
    await page.locator('#fm-side').waitFor({ state: 'visible' });
    await page.locator(`#fm-tree-apps .mat-tree__item[data-fm-group="matos"] > .mat-tree__row`).click();
    await page.waitForURL(/app=matos/);
    await page.waitForFunction(() => !document.querySelector('.mv-fm').classList.contains('is-side-open'));
    expectTrue(await page.locator(`[data-fm-group-section="matos"] [data-fm-open-volume="${local}"]`).isVisible(), 'the group, one column');
    await page.setViewportSize({ width: 1360, height: 900 });
  });

  const smb =(process.env.MATOS_E2E_SMB || '').split(':');
  if (smb.length === 4) {
    const share = 'e2e-smb';
    await check('volumes: an SMB share is tested before it is saved, its password never comes back', async () => {
      await page.goto(BASE + '/Volumes/Edit');
      await page.fill('#Input_Name', share);
      await page.selectOption('#Input_Kind', 'Smb');
      await page.fill('#Input_SmbHost', smb[0]);
      await page.fill('#Input_Share', smb[1]);
      await page.fill('#Input_Username', smb[2]);
      await page.fill('#Input_Password', 'wrong-password');
      await page.fill('#Input_Description', 'The e2e share');
      await Promise.all([page.waitForNavigation(), page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])')]);
      expectEqual(await page.locator('[data-volume-test].mat-alert--danger').count(), 1, 'a wrong password is refused before anything is saved');
      expectEqual(await page.locator('#Input_Password').inputValue(), '', 'the typed password is not sent back');

      await page.fill('#Input_Password', smb[3]);
      await Promise.all([page.waitForNavigation(), page.click('button[formaction*="Test"]')]);
      expectEqual(await page.locator('[data-volume-test].mat-alert--success').count(), 1, 'the test works: ' + await page.locator('[data-volume-test]').innerText());
      expectTrue((await page.locator('[data-volume-test]').innerText()).includes('writable'), 'and says it is writable');

      await page.fill('#Input_Password', smb[3]);
      await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.click('form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])')]);
      const row = page.locator(`tr[data-volume="${share}"]`);
      expectTrue((await row.innerText()).includes('Network share (SMB)'), 'listed as a share');
      await Promise.all([page.waitForNavigation(), row.locator('button[aria-label^="Test"]').click()]);
      expectTrue((await toast()).includes('Mounted'), 'the test from the list: ' + await toast());

      await page.goto(`${BASE}/Volumes/Edit?name=${share}`);
      expectTrue(!(await page.content()).includes(smb[3]), 'the stored password is not in the page');
      expectEqual(await page.locator('#Input_Password').getAttribute('placeholder'), 'Stored', 'the field says a password is stored');
    });

    const appId = process.env.MATOS_E2E_FOLDER_APP;
    if (appId) {
      await check(`volumes: ${appId} at install: its volumes shown, one on the share, one on a share made right there, a further folder read-only`, async () => {
        await page.goto(`${BASE}/Store/Install?id=${appId}`);
        const appName = (await page.locator('h1').first().innerText()).trim();
        // in sight before the Install button (owner 2026-12-04), no fold to open
        expectTrue(await page.locator('[data-install-choices] [data-storage]').isVisible(), 'where it keeps its data is in sight');
        const folders = page.locator('select[data-folder]');
        expectTrue(await folders.count() >= 1, 'the volumes of the app are shown');
        expectTrue((await page.locator('[data-storage]').innerText()).includes('Inside the app:'), 'with where they are inside the app');
        await folders.first().selectOption(share);
        let second = null;
        if (await folders.count() > 1) {
          await folders.nth(1).selectOption('+new-share');
          await page.locator('#new-share[open]').waitFor();
          await page.fill('#ns-name', 'e2e-smb2');
          await page.fill('#ns-host', smb[0]);
          await page.fill('#ns-share', smb[1]);
          await page.fill('#ns-user', smb[2]);
          await page.fill('#ns-password', smb[3]);
          await page.click('[data-new-share-submit]');
          await page.locator('#new-share').waitFor({ state: 'hidden', timeout: 90000 });
          expectEqual(await folders.nth(1).inputValue(), 'e2e-smb2', 'the share made in the dialog is chosen');
          expectTrue(await page.locator('#mount-0-volume option[value="e2e-smb2"]').count() === 1, 'and offered everywhere on the page');
          second = 'e2e-smb2';
        }

        await page.selectOption('#mount-0-volume', local);
        await page.fill('#mount-0-path', '/mnt/e2e');
        await page.check('#mount-0-ro');
        await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('.mv-storepage__install').first().click()]);
        await jobEnds(page, 6);
        const containers = execFileSync('docker', ['ps', '--filter', `label=matos.instance=${appId}`, '--format', '{{.Names}}']).toString().split('\n').filter(Boolean);
        const mounts = JSON.parse(execFileSync('docker', ['inspect', '--format', '{{json .Mounts}}', ...containers]).toString().split('\n').filter(Boolean).map(l => l).join('').replace(/\]\[/g, ','));
        expectTrue(mounts.some(m => m.Name === share), 'the share is mounted: ' + JSON.stringify(mounts.map(m => m.Name)));
        if (second) {
          expectTrue(mounts.some(m => m.Name === second), 'the share made in the dialog is mounted');
        }

        const further = mounts.find(m => m.Name === local);
        expectTrue(further && further.Destination === '/mnt/e2e' && further.RW === false, 'the further folder is read-only at its path: ' + JSON.stringify(further));
        await page.goto(BASE + '/Volumes');
        expectTrue((await page.locator(`tr[data-volume="${share}"]`).innerText()).includes(appName), 'the list names the app that uses the share');
        await page.goto(`${BASE}/Volumes/Details?name=${local}`);
        expectTrue((await page.locator('main').innerText()).includes('Further folder'), 'the volume says which app has it as a further folder');

        // In use: not removed.
        await page.goto(`${BASE}/Volumes/Edit?name=${share}`);
        await page.click('form.mat-form button.mat-btn--danger');
        await Promise.all([page.waitForNavigation(), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        expectTrue((await toast()).includes('not removed'), 'a volume in use is not removed: ' + await toast());

        // The app's page Data folders: back to its own volumes, the further folder removed (deployed again).
        await page.goto(BASE + '/Apps');
        const appLink = page.locator('a[href*="/Apps/Details?id="]', { hasText: appName }).first();
        const id = new URL(await appLink.getAttribute('href'), BASE).searchParams.get('id');
        await page.goto(`${BASE}/Apps/Folders?id=${id}`);
        expectEqual(await folders.first().inputValue(), share, 'the page shows the choice');
        expectEqual(await page.locator('#mount-0-path').inputValue(), '/mnt/e2e', 'and the further folder');
        for (let i = 0; i < await folders.count(); i++) {
          await folders.nth(i).selectOption('');
        }

        await page.locator('[data-mount-row]').first().locator('[data-mount-remove]').click();
        await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.click('form.mat-form button[type=submit]')]);
        await jobEnds(page, 6);
        const after = execFileSync('docker', ['ps', '--filter', `label=matos.instance=${appId}`, '--format', '{{.Mounts}}']).toString();
        expectTrue(!after.includes(share) && !after.includes(local), 'the app left the share and the further folder: ' + after);

        await page.goto(`${BASE}/Apps/Uninstall?id=${id}`);
        await page.check('#DeleteData');
        if (await page.locator('#BackupFirst').count() > 0) { await page.uncheck('#BackupFirst'); }
        await page.click('form button.mat-btn--danger');
        await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        await jobEnds(page, 6);
        if (second) {
          await page.goto(`${BASE}/Volumes/Details?name=${second}`);
          await page.locator('form button.mat-btn--danger').click();
          await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        }
      });
    }

    await check('volumes: the share is removed, its files stay on the share', async () => {
      await page.goto(`${BASE}/Volumes/Edit?name=${share}`);
      await page.click('form.mat-form button.mat-btn--danger');
      await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      expectEqual(await page.locator(`tr[data-volume="${share}"]`).count(), 0, 'gone from the list: ' + await toast());
    });
  }

  await check('volumes: the volume of this machine is removed', async () => {
    await page.goto(`${BASE}/Volumes/Edit?name=${local}`);
    await page.click('form.mat-form button.mat-btn--danger');
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    expectEqual(await page.locator(`tr[data-volume="${local}"]`).count(), 0, 'gone: ' + await toast());
  });
}

// Deletes a backup task of that name through its page (its menu, Delete, the dialog) when the list has it; nothing when it does not. Checks call it before
// they make a task and after, in a finally, so a check that failed halfway leaves nothing behind.
async function removeTask(page, name) {
  for (let i = 0; i < 3; i++) {
    await page.goto(BASE + '/Backups', { waitUntil: 'networkidle' });
    const card = page.locator(`[data-plans] [data-plan="${name}"]`).first();
    if (await card.count() === 0) { return; }
    await Promise.all([page.waitForURL(/\/Backups\/Task\?id=/), card.locator('a.mv-bk-task__head').click()]);
    await page.click('[data-menu-toggle="task-more"]');
    await page.click('[data-task-delete]');
    await Promise.all([page.waitForURL(u => u.pathname === '/Backups'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
  }
}

// Deletes every backup of a task (all apps and volumes) through the list of all backups; a task deleted keeps its backups, and a new task of the same name
// would take them back.
async function removeBackupsOf(page, name) {
  for (let i = 0; i < 30; i++) {
    await page.goto(BASE + '/Backups/History?plan=' + encodeURIComponent(name), { waitUntil: 'networkidle' });
    const button = page.locator('[data-history] tbody tr form[action*="handler=Delete"] button').first();
    if (await button.count() === 0) { break; }
    await button.click();
    await Promise.all([page.waitForNavigation(), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
  }
  // what is left (more than 30, or backups that cannot be deleted now) is said, so a count that fails later is understood
  await page.goto(BASE + '/Backups/History?plan=' + encodeURIComponent(name), { waitUntil: 'networkidle' });
  const left = await page.locator('[data-history] tbody tr').count();
  if (left > 0) { console.log(`        (${left} backup(s) of the task ${name} are left: ${(await page.locator('[data-history] tbody tr').allInnerTexts()).map(t => t.replace(/\s+/g, ' ').slice(0, 80)).join(' | ')})`); }
}

// The backup tasks for real (docs/ARCHITECTURE.md "Backup tasks"): MATOS_E2E_BACKUP_APP (the slug of an installed app; it is copied live, never stopped) and a
// volume with a file; with MATOS_E2E_FTP="<host>:<port>:<user>:<password>:<folder>[:<none|explicit|implicit>]" (a throwaway FTP server in the shared network) the
// backups go to an FTP target, else to this machine. A task made in the wizard, by hand only; Back up now, its card, its page (the chart, the version browser,
// the settings, the log), every backup, the download, the volume restored as a copy through the guided restore (its file read back); then everything it made
// is removed again.
async function backupPlans(page) {
  if (!process.env.MATOS_E2E_BACKUP_APP) {
    console.log('  (MATOS_E2E_BACKUP_APP runs a task for real, MATOS_E2E_FTP to an FTP target)');
    return;
  }

  const ftp = process.env.MATOS_E2E_FTP ? process.env.MATOS_E2E_FTP.split(':') : null;
  const [host, port, user, password, folder, encryption = 'none'] = ftp || [];
  const app = process.env.MATOS_E2E_BACKUP_APP;
  const volume = 'e2e-backup';
  const target = ftp ? 'E2E FTP' : 'This machine';
  const plan = 'E2E backup task';
  const content = 'plan-' + Date.now();
  const toast = async () => (await page.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | ');
  let appName = app;
  let copy = null;
  let taskHref = null;
  const submit = 'form.mat-form button[type=submit]:not([formnovalidate]):not([formaction*="Test"])';
  const card = () => page.locator(`[data-plans] [data-plan="${plan}"]`);

  if (ftp) {
    await check('backup tasks: an FTP target is made, tested, and its password is never shown again', async () => {
      await page.goto(BASE + '/Backups/TargetEdit');
      expectEqual(await page.locator('#Input_Kind option[value="Ftp"]').count(), 1, 'FTP is a kind (the engine has it)');
      await page.selectOption('#Input_Kind', 'Ftp');
      expectTrue(await page.locator('#Input_FtpHost').isVisible() && await page.locator('#Input_Host').isHidden(), 'the fields of FTP show, those of SFTP hide');
      await page.fill('#Input_Name', target);
      await page.fill('#Input_FtpHost', host);
      await page.fill('#Input_FtpPort', port);
      await page.selectOption('#Input_Encryption', encryption);
      await page.fill('#Input_FtpFolder', folder);
      await page.fill('#Input_FtpUsername', user);
      await page.fill('#Input_FtpPassword', password);
      await Promise.all([page.waitForURL(/handler=Test/), page.click('button[formaction*="Test"]')]);
      expectEqual(await page.locator('[data-target-test].mat-alert--success').count(), 1, 'the connection works: ' + await page.locator('[data-target-test]').innerText());
      await page.fill('#Input_FtpPassword', password);
      await Promise.all([page.waitForURL(u => u.pathname === '/Backups/Targets'), page.click(submit)]);
      const row = page.locator('table.mat-table tbody tr', { hasText: target });
      expectTrue((await row.innerText()).includes('FTP / FTPS'), 'listed with its kind: ' + await toast());
      await row.locator('a[href*="TargetEdit"]').first().click();
      expectTrue(!(await page.content()).includes(password), 'the stored password is not in the page');
      expectEqual(await page.locator('#Input_FtpPassword').getAttribute('placeholder'), 'Stored', 'the field says a password is stored');
    });
  }

  await check('backup tasks: a volume of this machine with a file in it', async () => {
    await page.goto(BASE + '/Volumes/Edit');
    await page.fill('#Input_Name', volume);
    await page.selectOption('#Input_Kind', 'Local');
    await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.click(submit)]);
    execFileSync('docker', ['run', '--rm', '-v', `${volume}:/data`, 'busybox:latest', 'sh', '-c', `echo ${content} > /data/e2e-backup.txt`]);
  });

  await check('backup tasks: the wizard makes a task for one app and one volume, by hand, keeping the last 3', async () => {
    await removeTask(page, plan); // one left behind by an earlier run
    await removeBackupsOf(page, plan); // and its backups: a new task of the same name would take them back
    await page.goto(BASE + '/Backups/Plan');
    // 1 What
    await page.check('input[name="Input.What"][value="chosen"]');
    const appBox = page.locator(`input[name="Input.Apps"][value="${app}"]`);
    expectEqual(await appBox.count(), 1, `the app ${app} is offered`);
    appName = (await page.locator('label.mat-check', { has: appBox }).innerText()).trim();
    await appBox.check();
    await page.check(`input[name="Input.Volumes"][value="${volume}"]`);
    await page.click('[data-wizard-next]');
    // 2 Where: the app is copied live, the shared dev stack is never stopped
    await page.check(`input[name="Input.Target"][data-bk-label="${target}"]`);
    await page.uncheck('#Input_StopApps');
    await page.click('[data-wizard-next]');
    // 3 When
    await page.check('input[name="Input.Repeat"][value="Manual"]');
    expectTrue(await page.locator('#Input_Time').isHidden(), 'by hand only asks for no time');
    await page.click('[data-wizard-next]');
    // 4 How long
    await page.check('input[name="Input.KeepMode"][value="last"]');
    await page.fill('#Input_KeepLast', '3');
    await page.click('[data-wizard-next]');
    // 5 Summary
    const summary = await page.locator('[data-bk-summary]').innerText();
    for (const words of [appName, volume, target, 'By hand only', 'The last 3']) {
      expectTrue(summary.includes(words), `the summary says ${words}: ${summary}`);
    }
    await page.fill('#Input_Name', plan);
    await Promise.all([page.waitForURL(u => u.pathname === '/Backups'), page.click('[data-wizard-submit]')]);
    expectEqual(await card().count(), 1, 'the task is a card: ' + await toast());
    const text = await card().innerText();
    for (const words of ['By hand only', target, appName, volume, 'Never run']) {
      expectTrue(text.includes(words), `the card says ${words}: ${text}`);
    }
    taskHref = await card().locator('a.mv-bk-task__head').getAttribute('href');
  });

  await check('backup tasks: Back up now runs it as a job, the card says Succeeded with the size', async () => {
    await page.goto(BASE + '/Backups');
    await Promise.all([page.waitForURL(/\/Jobs\/Details/), card().locator('form[action*="handler=Run"] button').click()]);
    await jobEnds(page, 10);
    await page.goto(BASE + '/Backups');
    const text = await card().innerText();
    expectTrue(/Succeeded/.test(text), 'the last run worked: ' + text);
    const size = await card().locator('.mv-bk-facts > div').first().locator('dd small').innerText();
    expectTrue(/^[1-9][0-9.,]* (B|KB|MB|GB)$/.test(size.trim()), 'the last run says what it wrote: ' + size);
    expectEqual(await card().getAttribute('data-state'), 'succeeded', 'its state');
    expectTrue(/[1-9]/.test(await page.locator('[data-bk-stat="space"] .mat-stat__value').innerText()), 'the strip counts the space');
  });

  await check('backup tasks: its page has the chart, the version browser, the settings and the log', async () => {
    await page.goto(BASE + taskHref, { waitUntil: 'networkidle' });
    expectTrue(/Succeeded$/.test((await page.locator('[data-task-state]').innerText()).trim()), 'the state in the head');
    const bar = page.locator('[data-bk-chart] .mv-bk-chart__bar').last();
    expectTrue(await bar.count() === 1, 'a bar for the run');
    expectTrue(await bar.evaluate(b => b.getBoundingClientRect().height) > 2, 'the bar has its height (js/backups.js)');
    await page.goto(BASE + taskHref + '&tab=versions', { waitUntil: 'networkidle' });
    expectEqual(await page.locator('[data-bk-subject]').count(), 2, 'the app and the volume');
    await page.click(`[data-bk-subject="volume:${volume}"]`);
    await page.waitForURL(/of=volume/);
    expectEqual(await page.locator('[data-bk-versions] [data-version]').count(), 1, 'one version of the volume');
    expectTrue((await page.locator('[data-bk-versions]').innerText()).toLowerCase().includes(target.toLowerCase()), 'kept at the target');
    await page.goto(BASE + taskHref + '&tab=settings', { waitUntil: 'networkidle' });
    const settings = await page.locator('main').innerText();
    for (const words of ['The last 3', target, 'Kept running', 'Integrity check']) {
      expectTrue(settings.includes(words), `the settings say ${words}`);
    }
    await page.goto(BASE + taskHref + '&tab=log', { waitUntil: 'networkidle' });
    expectEqual(await page.locator('[data-bk-runs] li.mat-timeline__ok').count(), 1, 'one run that worked');
    expectTrue(await page.locator('[data-bk-jobs] a[href^="/Jobs/Details"]').count() >= 1, 'the job of Back up now (and those of a task of the same name before)');
  });

  await check('backup tasks: every backup is in the list, and the volume downloads', async () => {
    await page.goto(BASE + '/Backups/History?plan=' + encodeURIComponent(plan));
    expectEqual(await page.locator(`[data-history] tr[data-backup="${volume}"]`).count(), 1, 'the backup of the volume');
    expectEqual(await page.locator(`[data-history] tr[data-backup="${appName}"]`).count(), 1, 'the backup of the app');
    const href = await page.locator(`[data-history] tr[data-backup="${volume}"] a[href*="handler=Download"]`).getAttribute('href');
    const response = await page.request.get(BASE + href);
    expectEqual(response.status(), 200, 'the download');
    expectTrue((await response.body()).length > 512, 'it has the archive');
  });

  await check('backup tasks: the guided restore puts the volume back as a copy beside it, with its file', async () => {
    await page.goto(BASE + '/Backups/Restore');
    await Promise.all([page.waitForURL(/task=/), page.click(`[data-restore-task="${plan}"]`)]);
    expectEqual(await page.locator('.mat-steps li.is-done').count(), 1, 'step 1 is done');
    await Promise.all([page.waitForURL(/run=/), page.locator('[data-restore-run]').first().click()]);
    await Promise.all([page.waitForURL(/id=/), page.click(`[data-restore-item="${volume}"]`)]);
    expectEqual(await page.locator('.mat-steps li.is-done').count(), 3, 'the last step');
    await page.check('input[name="Mode"][value="copy"]');
    copy = await page.locator('input[name^="Names["]').first().inputValue();
    expectTrue(copy.startsWith(volume + '-copy-'), 'the copy gets a name of its own: ' + copy);
    await page.click('[data-restore-go]');
    await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
    await jobEnds(page, 6);
    const read = execFileSync('docker', ['run', '--rm', '-v', `${copy}:/d`, 'busybox:latest', 'cat', '/d/e2e-backup.txt']).toString().trim();
    expectEqual(read, content, 'the file of the copy');
    await page.goto(BASE + '/Volumes');
    expectEqual(await page.locator(`tr[data-volume="${copy}"]`).count(), 1, 'the copy is listed under Volumes');
  });

  await check('backup tasks: the backups, the task, the target and the volumes are removed again', async () => {
    await removeBackupsOf(page, plan);

    await removeTask(page, plan);
    await page.goto(BASE + '/Backups');
    expectEqual(await card().count(), 0, 'the task is gone');

    if (ftp) {
      await page.goto(BASE + '/Backups/Targets');
      await page.locator('table.mat-table tbody tr', { hasText: target }).locator('a[href*="TargetEdit"]').first().click();
      await page.click('form.mat-form button.mat-btn--danger');
      await Promise.all([page.waitForNavigation(), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      await page.goto(BASE + '/Backups/Targets');
      expectEqual(await page.locator('table.mat-table tbody tr', { hasText: target }).count(), 0, 'the target is gone: ' + await toast());
    }

    for (const name of [copy, volume].filter(Boolean)) {
      await page.goto(`${BASE}/Volumes/Edit?name=${name}`);
      await page.click('form.mat-form button.mat-btn--danger');
      await Promise.all([page.waitForURL(u => u.pathname === '/Volumes'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      expectEqual(await page.locator(`tr[data-volume="${name}"]`).count(), 0, `the volume ${name} is gone: ` + await toast());
    }
  });
}

// The backups like Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"), light, dark, on a phone and in a window of the home screen, with whatever the stack has:
// the strip and the task cards, a task's page and its tabs, the wizard one step at a time with its summary, the restore one step per page (nothing is
// restored), every backup. MATOS_E2E_ONLY=backups runs this and backupPlans; MATOS_E2E_SHOTS=<folder> keeps pictures.
async function backupTasks(signedIn, modes) {
  const shots = process.env.MATOS_E2E_SHOTS || '';
  const shot = async (page, name) => { if (shots) { await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); } };
  const sideways = async (page, what) => {
    const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expectTrue(wide <= 1, `${what} scrolls sideways by ${wide}px`);
  };
  // A throwaway task by hand, so the page of a task and its tabs are looked at on every stack (removed again at the end).
  const look = 'E2E look';
  const setup = await signedIn(modes[0][1]);
  await check('backups: the empty state when there is no task, then a throwaway task (every day, paused) so a task page is always there to look at', async () => {
    const p = setup.page;
    await removeTask(p, look);
    await p.goto(BASE + '/Backups', { waitUntil: 'networkidle' });
    if (await p.locator('.mv-bk-task').count() === 0) {
      expectTrue(await p.locator('[data-bk-empty]').isVisible(), 'no task: the empty state offers one');
      expectEqual(await p.locator('[data-bk-empty] a[href="/Backups/Plan"]').count() >= 1, true, 'it offers to create one');
    } else {
      console.log('        (the stack has tasks: the empty state is not looked at)');
    }
    await p.goto(BASE + '/Backups/Plan');
    for (let i = 0; i < 3; i++) { await p.click('[data-wizard-next]'); }
    await p.check('input[name="Input.KeepMode"][value="last"]');
    await p.click('[data-wizard-next]');
    await p.fill('#Input_Name', look);
    await p.uncheck('#Input_Enabled');
    await Promise.all([p.waitForURL(u => u.pathname === '/Backups'), p.click('[data-wizard-submit]')]);
    expectEqual(await p.locator(`[data-plans] [data-plan="${look}"]`).count(), 1, 'the task is there: ' + (await p.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | '));
  });
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    let taskHref = null;
    await check(`backups (${mode}): the strip on top and a card per task with its state, times, schedule, target and size`, async () => {
      await page.goto(BASE + '/Backups', { waitUntil: 'networkidle' });
      expectEqual(await page.locator('[data-bk-overview] .mat-stat').count(), 4, 'protected apps, the last success, what needs attention, the space');
      expectTrue(/of \d+/.test(await page.locator('[data-bk-stat="protected"]').innerText()), 'the apps protected of all');
      expectEqual(await page.locator('a[href="/Backups/Plan"]').first().isVisible(), true, 'Create a task');
      expectEqual(await page.locator('main a[href="/Backups/Restore"]').count(), 1, 'Restore');
      const tabs = (await page.locator('.mat-tabs .mat-tab').allInnerTexts()).map(t => t.trim());
      expectEqual(tabs, ['Tasks', 'All backups', 'Targets'], 'the tabs');
      const cards = page.locator('.mv-bk-task');
      if (await cards.count() === 0) {
        expectEqual(await page.locator('[data-bk-empty]').count(), 1, 'no task: the empty state offers one');
      }
      for (let i = 0; i < await cards.count(); i++) {
        const c = cards.nth(i);
        expectEqual(await c.locator('.mv-bk-task__pills .mat-pill').first().isVisible(), true, 'a pill of its state');
        expectTrue(/^(Succeeded|Failed|Running|Never run)$/.test((await c.locator('.mv-bk-task__pills .mat-pill').first().innerText()).replace(/^State:\s*/, '').trim()), 'the state in a word');
        expectEqual((await c.locator('.mv-bk-facts dt').allInnerTexts()).map(t => t.trim().toLowerCase()), ['last run', 'next run', 'schedule', 'target', 'size'], 'the facts of a task');
      }
      const lookHead = page.locator(`[data-plans] [data-plan="${look}"] a.mv-bk-task__head`);
      taskHref = await lookHead.count() ? await lookHead.getAttribute('href') : await cards.count() ? await cards.first().locator('a.mv-bk-task__head').getAttribute('href') : null;
      await sideways(page, '/Backups');
      await shot(page, `backups-${mode}`);
    });

    if (taskHref) {
      await check(`backups (${mode}): a task's page has its head and the tabs Overview, Versions, Settings and Log`, async () => {
        const wanted = { '': '[data-bk-chart]', versions: '[data-bk-browser], main .mat-empty', settings: '#integrity', log: '[data-bk-runs], main .mat-empty' };
        for (const [tab, selector] of Object.entries(wanted)) {
          const response = await page.goto(BASE + taskHref + (tab ? '&tab=' + tab : ''), { waitUntil: 'networkidle' });
          expectEqual(response.status(), 200, (tab || 'overview') + ' status');
          expectEqual(await page.locator('h1').count(), 1, 'one h1');
          expectTrue(await page.locator('.mv-bk-hero [data-task-state]').isVisible(), 'the state in the head');
          expectEqual((await page.locator('.mat-tabs .mat-tab').allInnerTexts()).map(t => t.replace(/\d+/g, '').trim()), ['Overview', 'Versions', 'Settings', 'Log'], 'the tabs');
          expectTrue(await page.locator(selector).first().isVisible(), (tab || 'overview') + ': ' + selector);
          await sideways(page, 'the tab ' + (tab || 'overview'));
          await shot(page, `backups-task-${tab || 'overview'}-${mode}`);
        }
      });
    }

    await check(`backups (${mode}): the wizard of a task, one step at a time, its summary follows the choices`, async () => {
      await page.goto(BASE + '/Backups/Plan', { waitUntil: 'networkidle' });
      expectEqual(await page.locator('.mat-wizard__step:visible').count(), 1, 'one step shows');
      expectTrue(await page.locator('[data-wizard-back]').isHidden(), 'no Back on the first step');
      await sideways(page, 'the wizard');
      await shot(page, `backups-wizard-${mode}`);
      await page.click('[data-wizard-next]');
      expectTrue(/Step 2 of 5: Where/.test(await page.locator('[data-wizard-status]').innerText()), 'Where comes second');
      expectEqual(await page.locator('input[name="Input.Target"][value="0"]').count(), 1, 'this machine is a place');
      await page.click('[data-wizard-back]');
      expectTrue(/Step 1 of 5/.test(await page.locator('[data-wizard-status]').innerText()), 'Back goes back');
      for (let i = 0; i < 2; i++) { await page.click('[data-wizard-next]'); }
      await page.check('input[name="Input.Repeat"][value="Weekly"]');
      await page.selectOption('#Input_Weekday', 'Friday');
      await page.fill('#Input_Time', '02:30');
      await page.click('[data-wizard-next]');
      expectTrue(await page.locator('input[name="Input.KeepMode"][value="smart"]').count() === 1, 'Smart recycle is offered');
      await page.click('[data-wizard-next]');
      expectEqual(await page.locator('[data-bk-sum="when"]').innerText(), 'Every week on Friday at 02:30', 'the summary follows the choice');
      expectTrue(await page.locator('[data-wizard-submit]').isVisible(), 'the last step saves');
      await shot(page, `backups-wizard-summary-${mode}`);
    });

    await check(`backups (${mode}): the restore, one step per page, ends on how to put it back (nothing is restored)`, async () => {
      await page.goto(BASE + '/Backups/Restore', { waitUntil: 'networkidle' });
      expectEqual(await page.locator('.mat-steps li').count(), 4, 'task, version, what, how');
      expectEqual(await page.locator('.mat-steps li.is-active').count(), 1, 'one step is current');
      await sideways(page, 'the restore');
      await shot(page, `backups-restore-${mode}`);
      if (await page.locator('[data-restore-task]').count() === 0) { console.log('        (skipped: nothing to restore on this stack, steps 2 to 4 not looked at)'); return; }
      await Promise.all([page.waitForURL(/task=/), page.locator('[data-restore-task]').first().click()]);
      await Promise.all([page.waitForURL(/run=/), page.locator('[data-restore-run]').first().click()]);
      await Promise.all([page.waitForURL(/id=/), page.locator('[data-restore-item]').first().click()]);
      expectEqual(await page.locator('input[name="Mode"][value="place"]').count(), 1, 'to its place');
      expectEqual(await page.locator('.mat-steps li.is-done').count(), 3, 'the steps before are done');
      await sideways(page, 'the last step of the restore');
      await shot(page, `backups-restore-how-${mode}`);
      await Promise.all([page.waitForURL(/run=/), page.locator('.mat-wizard__actions a', { hasText: 'Back' }).click()]);
      expectTrue(await page.locator('[data-restore-items]').isVisible(), 'Back leads to what');
    });

    await check(`backups (${mode}): every backup in one list with its tools`, async () => {
      await page.goto(BASE + '/Backups/History', { waitUntil: 'networkidle' });
      expectEqual(await page.locator('[data-history]').count(), 1, 'the list');
      expectTrue(await page.locator('[data-history] table.mat-table, [data-history] .mat-empty').first().isVisible(), 'a table or the empty state');
      await sideways(page, '/Backups/History');
    });

    if (mode === 'light') {
      await check('backups in a window of the home screen: the strip and the cards fit, the tabs a segmented control', async () => {
        await page.goto(BASE + '/', { waitUntil: 'networkidle' });
        await page.evaluate(() => { location.hash = '#/Backups'; });
        const frame = page.frameLocator('.os-window.is-active .os-window__frame');
        await frame.locator('[data-bk-overview]').waitFor({ timeout: 15000 });
        expectTrue(/mv-in-window/.test(await frame.locator('html').getAttribute('class') || ''), 'the page knows it is in the window');
        const wide = await frame.locator('html').evaluate(h => h.scrollWidth - h.clientWidth);
        expectTrue(wide <= 1, `the window scrolls sideways by ${wide}px`);
        if (shots) { await page.waitForTimeout(600); await page.screenshot({ path: `${shots}/backups-window.png` }); }
      });
    }
    await ctx.close();
  }
  await check('backups: the throwaway task is removed again', async () => {
    await removeTask(setup.page, look);
    await setup.page.goto(BASE + '/Backups');
    expectEqual(await setup.page.locator(`[data-plans] [data-plan="${look}"]`).count(), 0, 'it is gone');
  });
  await setup.ctx.close();
}

async function firstStart(browser, errors) {
  console.log('The first start');
  const looks = [
    ['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }],
    ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }],
    ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }],
  ];
  for (const [mode, options] of looks) {
    const ctx = await browser.newContext(options);
    const page = await ctx.newPage();
    page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
    await check(mode + ': every request goes to Welcome, one card at a time, nothing sideways', async () => {
      await page.goto(BASE + '/Apps');
      expectEqual(new URL(page.url()).pathname, '/Setup', 'went to Welcome');
      expectEqual(await page.locator('h1').count(), 1, 'h1');
      expectEqual(await page.locator('.ob-step.is-active').count(), 1, 'one step shown');
      expectEqual(await page.locator('.ob-desktop[data-wallpaper]').count(), 1, 'the wallpaper');
      expectEqual(await page.locator('[style]').count(), 0, 'elements with an inline style');
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, 'scrolls sideways by ' + wide + 'px');
    });
    await ctx.close();
  }

  const ctx = await browser.newContext({ viewport: { width: 1360, height: 900 } });
  const page = await ctx.newPage();
  page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
  await check('the account: the browser checks the fields, the server the password, then the engines', async () => {
    await page.goto(BASE + '/Setup');
    await page.click('.ob-step.is-active [data-ob-next]');
    await page.click('button[type=submit]');
    expectTrue(await page.locator('.mat-field.is-invalid').count() >= 3, 'empty fields are marked');
    await page.fill('#Input_Name', 'Anna');
    await page.fill('#Input_Email', 'anna@example.com');
    await page.fill('#Input_Password', 'anna-secret-1');
    await page.fill('#Input_ConfirmPassword', 'anna-secret-1');
    await Promise.all([page.waitForLoadState('load'), page.click('button[type=submit]')]);
    expectTrue((await page.locator('[data-validation-summary]').innerText()).includes('e-mail'), 'a password with the e-mail in it is refused');
    expectEqual(await page.locator('.ob-step.is-active h2').innerText(), 'Your account', 'back at the account');
    await page.fill('#Input_Password', 'blue-river-42');
    await page.fill('#Input_ConfirmPassword', 'blue-river-42');
    await Promise.all([page.waitForURL(/\/Setup\/Engines/), page.click('button[type=submit]')]);
  });
  // A browser that came as localhost went on at 127.0.0.1 at Welcome (the cookie is made there): the rest of the first start stays on that origin.
  const origin = new URL(page.url()).origin;
  // MatAi is an engine: always the fourth row, and a line of phase 1 after MatSMTP (SetupPlan.FirstEngines).
  await check('the engines: four fixed rows, MatAi the last, nothing to tick, no Back', async () => {
    expectTrue((await page.locator('.ob-engine').last().innerText()).includes('MatAi'), 'MatAi the last row');
    expectEqual(await page.locator('.ob-engine').count(), 4, 'fixed rows');
    expectTrue((await page.locator('.ob-lead').innerText()).includes('AI of your apps'), 'the lead names the AI');
    expectEqual(await page.locator('.ob-engines input').count(), 0, 'no box to tick');
    expectEqual(await page.locator('[data-ob-prev]').count(), 0, 'no Back');
  });
  await check('the engines: the one question of the updates, the recommended answer chosen', async () => {
    expectEqual(await page.locator('input[name="Updates"]').count(), 3, 'three answers');
    expectEqual(await page.locator('input[name="Updates"]:checked').getAttribute('value'), 'apps', 'apps and engines at night');
  });
  const state = await ctx.storageState();
  for (const [mode, options] of looks) {
    const lookCtx = await browser.newContext({ ...options, storageState: state });
    const look = await lookCtx.newPage();
    look.on('pageerror', e => errors.push(look.url() + ': ' + e.message));
    await check(mode + ': the engines, nothing sideways', async () => {
      await look.goto(origin + '/Setup/Engines');
      expectEqual(new URL(look.url()).pathname, '/Setup/Engines', 'on the engines');
      expectEqual(await look.locator('h1').count(), 1, 'h1');
      expectEqual(await look.locator('[style]').count(), 0, 'elements with an inline style');
      const wide = await look.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, 'scrolls sideways by ' + wide + 'px');
    });
    await lookCtx.close();
  }
  // Next starts real installs (MatDock, MatSMTP and MatAi): only with MATOS_FIRST_START_INSTALL=1 (catalog copies with subnets of their own, CLAUDE.md).
  if (process.env.MATOS_FIRST_START_INSTALL === '1') {
    let first = [];
    await check('Next on the engines queues MatDock, MatSMTP and MatAi, once', async () => {
      // the token of the form as it is now: posted once more below, like a second tab that still shows the engines
      const token = await page.locator('form[data-ob-flow] input[name="__RequestVerificationToken"]').inputValue();
      await Promise.all([page.waitForURL(/\/Setup\/Choose/), page.click('.ob-step.is-active button[type=submit]')]);
      const progress = await (await page.request.get(origin + '/api/setup/progress')).json();
      first = progress.steps.map(s => s.key + '#' + s.jobId);
      expectEqual(progress.steps.map(s => s.key), ['engine:matdock', 'engine:matsmtp', 'engine:matai'], 'the first lines');
      expectEqual(progress.phase, 1, 'phase 1');
      // a second visit (the back button, a second tab) does not start a second run
      await page.goto(origin + '/Setup/Engines');
      expectEqual(new URL(page.url()).pathname, '/Setup/Choose', 'the engines lead on to the choices');
      const again = await (await page.request.get(origin + '/api/setup/progress')).json();
      expectEqual(again.steps.map(s => s.key + '#' + s.jobId), first, 'the same lines and jobs');
      // a second POST of the engines (the old form of a second tab) does not queue a second run either
      const repost = await page.request.post(origin + '/Setup/Engines', { form: { __RequestVerificationToken: token }, maxRedirects: 0 });
      expectEqual(repost.status(), 302, 'the second post is sent on');
      expectEqual(new URL(repost.headers()['location'], origin).pathname, '/Setup/Choose', 'to the choices');
      const third = await (await page.request.get(origin + '/api/setup/progress')).json();
      expectEqual(third.steps.map(s => s.key + '#' + s.jobId), first, 'still the same lines and jobs');
    });
    await check('the way to the apps: three choices, the first engines said in one line', async () => {
      expectEqual(await page.locator('.ob-choice input[name=Reach]').count(), 3, 'three choices');
      expectTrue(await page.locator('input[name=Reach][value=free]').isChecked(), 'the free address is the default');
      expectEqual(await page.locator('.ob-engines').count(), 0, 'no engines to tick');
      expectEqual(await page.locator('[data-ob-step]').count(), 3, 'three cards: the tree, the certificates, the test');
      await page.waitForFunction(() => { const p = document.querySelector('[data-ob-phase1]'); return p && !p.hidden && p.textContent.indexOf('MatDock') >= 0; }, null, { timeout: 15000 });
    });
    const chooseState = await ctx.storageState();
    for (const [mode, options] of looks) {
      const lookCtx = await browser.newContext({ ...options, storageState: chooseState });
      const look = await lookCtx.newPage();
      look.on('pageerror', e => errors.push(look.url() + ': ' + e.message));
      await check(mode + ': the three cards of the way to the apps, nothing sideways', async () => {
        await look.goto(origin + '/Setup/Choose');
        expectEqual(new URL(look.url()).pathname, '/Setup/Choose', 'on the choices');
        await look.locator('label.ob-choice', { has: look.locator('input[value=home]') }).click();
        for (let card = 0; card < 3; card++) {
          expectEqual(await look.locator('.ob-step.is-active').count(), 1, 'one card shown');
          expectEqual(await look.locator('[style]').count(), 0, 'elements with an inline style');
          const wide = await look.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expectTrue(wide <= 1, 'card ' + (card + 1) + ' scrolls sideways by ' + wide + 'px');
          if (card < 2) { await look.click('.ob-step.is-active [data-ob-next]'); }
        }
      });
      await lookCtx.close();
    }
    await check('an own domain by hand: the records to create name matos and the wildcard of the domain', async () => {
      const domain = 'e2e-' + Date.now().toString(36) + '.example.net';
      await page.locator('label.ob-choice', { has: page.locator('input[value=domain]') }).click();
      await page.fill('#BaseDomain', domain);
      await page.locator('label.mat-choice', { has: page.locator('input[name=DnsProvider][value=manual]') }).click();
      expectTrue(await page.locator('[data-ob-records]').isVisible(), 'the records card shows');
      const names = await page.locator('[data-ob-records] tr[data-ob-record="a"] [data-ob-record-name]').allInnerTexts();
      expectEqual(names, ['matos.' + domain, '*.' + domain], 'A records for matos and the wildcard');
      expectEqual(await page.locator('[data-ob-records] td:not([data-label])').count(), 0, 'every cell has its data-label');
      await page.fill('#DnsCname', 'home.example.org');
      expectEqual(await page.locator('[data-ob-records] tr[data-ob-record="cname"]:not([hidden])').count(), 2, 'a host name gives CNAME records');
      expectEqual(await page.locator('[data-ob-records] tr[data-ob-record="a"]:not([hidden])').count(), 0, 'and no A records');
      await page.fill('#DnsCname', '');
      await page.fill('#BaseDomain', '');
    });
    await check('at home: the certificates say plain http, the test has no failed required row', async () => {
      await page.locator('label.ob-choice', { has: page.locator('input[value=home]') }).click();
      expectTrue(await page.locator('#Name').isDisabled(), 'the name is not sent for "at home"');
      await page.click('.ob-step.is-active [data-ob-next]');
      expectEqual(await page.locator('.ob-step.is-active h2').innerText(), 'Certificates', 'on to the certificates');
      expectTrue((await page.locator('.ob-step.is-active .ob-panel:not([hidden])').innerText()).includes('plain http'), 'at home: plain http');
      await page.click('.ob-step.is-active [data-ob-next]');
      expectEqual(await page.locator('.ob-step.is-active h2').innerText(), 'A quick test', 'on to the test');
      expectEqual(await page.locator('[data-ob-dots] li.is-active').count(), 1, 'one dot');
      expectEqual(await page.locator('[data-ob-dots] li').nth(3).getAttribute('aria-current'), 'step', 'still the dot of the way to the apps');
      await page.waitForFunction(() => { const r = document.querySelector('[data-ob-test-row="ports80"]'); return r && ['done', 'failed', 'warn', 'skip'].indexOf(r.getAttribute('data-state')) >= 0; }, null, { timeout: 30000 });
      expectEqual(await page.locator('[data-ob-test-row]:not([hidden])').count(), 1, 'at home only the ports here');
      expectEqual(await page.locator('[data-ob-test-row="ports80"]').getAttribute('data-state'), 'done', 'the ports 80 and 443 are free here');
      expectEqual(await page.locator('[data-ob-test-summary]').innerText(), 'MatOS sets up its engines for use here at home.', 'the summary');
      expectTrue(await page.locator('[data-ob-go]').isEnabled(), 'Set up the rest stays enabled');
    });
    await check('Set up the rest: a line per engine in plain words, the self check last, the next screen at any time', async () => {
      await Promise.all([page.waitForURL(/\/Setup\/Progress/), page.click('[data-ob-go]')]);
      expectTrue(await page.locator('[data-ob-task]').count() >= 4, 'a line per engine at least');
      const labels = await page.locator('[data-ob-task] .ob-task__label').allInnerTexts();
      expectEqual(labels[0], 'App manager (MatDock)', 'MatDock first, in plain words');
      expectEqual(labels[1], 'Mail (MatSMTP)', 'MatSMTP second (the first phase)');
      expectTrue(!labels.includes('Address updater (Matddns)'), 'no address updater at home');
      expectEqual(await page.locator('[data-ob-task]').last().getAttribute('data-ob-task'), 'selfcheck', 'the self check is the last line');
      expectEqual(await page.locator('[data-ob-countdown]').count(), 0, 'no countdown');
      const next = page.locator('[data-ob-next-screen]');
      const nextText = await next.innerText();
      expectTrue(nextText.startsWith('Next:') || nextText.startsWith('Go to my home screen'), 'the next screen, while it works');
      const nextHref = await next.getAttribute('href');
      expectEqual((await page.request.get(new URL(nextHref, page.url()).href)).status(), 200, 'the next screen is there');
      await page.waitForFunction(() => document.querySelector('[data-ob-progress]').getAttribute('data-ob-phase') !== 'working', null, { timeout: 15 * 60 * 1000 });
      expectEqual(await page.getAttribute('[data-ob-progress]', 'data-ob-phase'), 'ready', 'all done');
      expectTrue(await page.locator('[data-ob-next-screen]').isVisible(), 'the next screen when it is done');
    });
    await check('Next: the sign-in in MatIdentity, or the mail without it', async () => {
      const withIdentity = (await page.locator('[data-ob-next-screen]').getAttribute('href')).endsWith('/Setup/Account');
      await Promise.all([page.waitForLoadState('load'), page.click('[data-ob-next-screen]')]);
      const path = new URL(page.url()).pathname;
      if (withIdentity) {
        expectEqual(path, '/Setup/Account', 'on the sign-in');
        await page.waitForFunction(() => { const p = document.querySelector('[data-ob-progress]'); return !p || p.getAttribute('data-ob-phase') !== 'working'; }, null, { timeout: 5 * 60 * 1000 });
        await page.waitForLoadState('load');
        const accountPhase = await page.locator('[data-ob-progress]').getAttribute('data-ob-phase').catch(() => null);
        if (await page.locator('[data-ob-progress][data-ob-wait]').count()) {
          // with the line "signin" the screen ends ready (or partial: then its line says why); ready names the e-mail
          expectTrue(accountPhase === 'ready' || accountPhase === 'partial', 'the sign-in line is over: ' + accountPhase);
          if (accountPhase === 'ready') {
            expectTrue(await page.locator('.ob-card > [data-ob-when="ready"]:not(.ob-done)').isVisible(), 'the ready block is shown');
            expectTrue((await page.locator('.ob-card').innerText()).includes('anna@example.com'), 'the ready block names the e-mail');
          }
        }
        expectTrue((await page.locator('.ob-note').innerText()).includes('admin'), 'the break-glass note');
        await Promise.all([page.waitForURL(/\/Setup\/Mail/), page.click('[data-ob-next-screen]')]);
      } else {
        expectEqual(path, '/Setup/Mail', 'without MatIdentity the mail follows');
      }
    });
    await check('the mail: the facts of MatSMTP, and Later leaves the assistant', async () => {
      expectEqual(new URL(page.url()).pathname, '/Setup/Mail', 'on the mail');
      expectEqual(await page.locator('dl.mat-kv[data-ob-mail] [data-ob-fact]').count(), 3, 'answers, accounts, health');
      expectEqual(await page.locator('form.mat-form[novalidate] input[name=AdminEmail][type=email]').count(), 1, 'where MatOS writes to you');
    });
    const endState = await ctx.storageState();
    for (const [mode, options] of looks) {
      const lookCtx = await browser.newContext({ ...options, storageState: endState });
      const look = await lookCtx.newPage();
      look.on('pageerror', e => errors.push(look.url() + ': ' + e.message));
      await check(mode + ': the sign-in and the mail, nothing sideways', async () => {
        const own = { '/Setup/Account': 'Your account in MatIdentity', '/Setup/Mail': 'Notifications and mail' };
        for (const screen of ['/Setup/Account', '/Setup/Mail']) {
          await look.goto(origin + screen);
          expectEqual(await look.locator('h1').count(), 1, screen + ': h1');
          // a poll of its line (asked at once when the tab is shown again) keeps the screen's own headline and title
          if (await look.locator('[data-ob-progress][data-ob-wait]').count()) {
            await Promise.all([
              look.waitForResponse(r => r.url().includes('/api/setup/progress'), { timeout: 15000 }),
              look.evaluate(() => document.dispatchEvent(new Event('visibilitychange'))),
            ]);
            await look.waitForTimeout(200);
          }
          expectEqual((await look.locator('h1').innerText()).trim(), own[screen], screen + ': its own headline');
          expectTrue((await look.title()).startsWith(own[screen]), screen + ': its own title, not ' + (await look.title()));
          expectEqual(await look.locator('[style]').count(), 0, screen + ': elements with an inline style');
          const wide = await look.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expectTrue(wide <= 1, screen + ' scrolls sideways by ' + wide + 'px');
        }
      });
      await lookCtx.close();
    }
    const startTitle = () => page.waitForFunction(() => { const el = document.querySelector('.os-window.is-active [data-win-title]'); return !!el && el.textContent === 'Getting started'; }, null, { timeout: 15000 });
    await check('Later leaves the assistant for the home screen, with the list "Getting started" in a window and no tour', async () => {
      await page.goto(origin + '/Setup/Mail');
      await Promise.all([page.waitForURL(u => !new URL(u).pathname.startsWith('/Setup')), page.click('button[formnovalidate]')]);
      expectEqual(new URL(page.url()).pathname, '/', 'on the home screen');
      expectEqual(new URL(page.url()).origin, origin, 'on the same origin (127.0.0.1 since Welcome)');
      await startTitle();
      expectEqual(new URL(page.url()).search, '', 'the query ?start=1 is gone');
      const list = page.frameLocator('.os-window.is-active .os-window__frame');
      await list.locator('[data-start-item="mail"]').waitFor();
      expectEqual(await list.locator('[data-start-item="mail"]').getAttribute('data-done'), 'false', 'Set up mail is not done');
      expectTrue((await list.locator('[data-start-item="mail"] .mat-item__title').innerText()).includes('Set up mail'), 'the row Set up mail');
      expectEqual(await page.locator('[data-ob-tour]').count(), 0, 'no tour on this visit');
    });
    await check('the widget Setup opens the list again (or, with a failed line, leads back to the progress)', async () => {
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
      if (await page.locator('.os-widget[data-window="/Start"]').count()) {
        await page.click('.os-widget[data-window="/Start"]');
        await startTitle();
      } else {
        // a line failed (the sign-in may end partial): the widget stays the way back to its Try again
        expectEqual(await page.locator('.os-widget[href="/Setup/Progress"]').count(), 1, 'the widget leads to the progress screen');
      }
    });
    // The page, the sign-in and the apps have to be one site for the browser (docs/ARCHITECTURE.md "On this computer alone"): a shortcut opens localhost.
    const came = new URL(origin);
    if (came.hostname === '127.0.0.1') { came.hostname = 'localhost'; }
    const appCtx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const app = await appCtx.newPage();
    await check('signed in once from ' + came.origin + ', an engine is open in the window without a second sign-in', async () => {
      await app.goto(came.origin + '/Account/Login');
      await app.locator('input[type=password]').waitFor();
      expectTrue(new URL(app.url()).port !== new URL(origin).port, 'the sign-in in MatIdentity, not the form of MatOS: ' + app.url());
      await app.locator('input[type=email], input[name*="user" i], input[name*="mail" i]').first().fill('anna@example.com');
      await app.fill('input[type=password]', 'blue-river-42');
      await Promise.all([app.waitForURL(u => new URL(u).pathname === '/'), app.locator('button[type=submit]').first().click()]);
      expectEqual(new URL(app.url()).origin, origin, 'MatOS is at the name of the sign-in');
      const tile = app.locator('#os-folder-system .os-app[data-about="/Engines?id=matdock"]').first();
      await app.goto(origin + '/#' + await tile.getAttribute('data-window'));
      const inWindow = app.frameLocator('.os-window.is-active iframe');
      await inWindow.locator('#app-frame').waitFor();
      const frame = inWindow.frameLocator('#app-frame');
      await frame.locator('.mat-main, main').first().waitFor();
      expectEqual(await frame.locator('input[type=password]').count(), 0, 'no second sign-in in the window');
    });
    await appCtx.close();
  }
  await ctx.close();

  await check('no script errors in the first start', async () => { expectEqual(errors, [], 'errors'); });
  await browser.close();
  const failed = results.filter(r => !r.ok).length;
  console.log('\n' + (results.length - failed) + ' of ' + results.length + ' checks passed');
  process.exit(failed ? 1 : 0);
}

// The MCP endpoint (docs/ARCHITECTURE.md "MCP"): a token made on the page, initialize, tools/list, read tools, the rules (an engine stays, an unknown app), with
// MATOS_E2E_MCP_APP (the catalog id of a small app) an install through install_app followed with get_job and its removal through uninstall_app (which asks for
// confirm first); then the token revoked and refused.
async function mcp(page) {
  const name = 'e2e mcp ' + Date.now();
  let secret = null;
  let rpcId = 0;
  const call = async (method, params, token = secret) => {
    const response = await fetch(BASE + '/mcp', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream', 'MCP-Protocol-Version': '2025-06-18', ...(token ? { Authorization: 'Bearer ' + token } : {}) },
      body: JSON.stringify({ jsonrpc: '2.0', id: ++rpcId, method, params }),
    });
    const text = await response.text();
    if (!response.ok) { return { status: response.status, text }; }
    const json = (response.headers.get('content-type') || '').includes('text/event-stream')
      ? JSON.parse(text.split('\n').filter(l => l.startsWith('data:')).map(l => l.slice(5)).join(''))
      : JSON.parse(text);
    return { status: response.status, json };
  };
  const tool = async (toolName, args = {}) => {
    const { status, json, text } = await call('tools/call', { name: toolName, arguments: args });
    if (status !== 200) { throw new Error(`${toolName}: HTTP ${status} ${text}`); }
    if (json.error) { throw new Error(`${toolName}: ${json.error.message}`); }
    const content = json.result.content.map(c => c.text).join('');
    return { error: json.result.isError === true, text: content, value: json.result.isError ? null : JSON.parse(content) };
  };

  await check('mcp: without a token /mcp answers 401 with a Bearer challenge', async () => {
    const response = await fetch(BASE + '/mcp', { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' }, body: '{}' });
    expectEqual(response.status, 401, 'status');
    expectTrue((response.headers.get('www-authenticate') || '').startsWith('Bearer'), 'a Bearer challenge');
  });

  await check('mcp: a token is made in the account, shown once with the lines for Claude, and listed', async () => {
    await page.goto(BASE + '/Account/TokenAdd');
    await page.click('form.mat-form button[type=submit]');
    expectTrue(page.url().includes('/Account/TokenAdd'), 'an empty name stays on the form');
    await page.fill('#Name', name);
    await page.selectOption('#Days', '7');
    await Promise.all([page.waitForLoadState('load'), page.click('form.mat-form button[type=submit]')]);
    await page.locator('pre.mat-code').first().waitFor();
    secret = (await page.locator('pre.mat-code').first().innerText()).trim();
    expectTrue(/^mos_[A-Za-z0-9_-]{43}$/.test(secret), 'the secret has its shape: ' + secret.slice(0, 8));
    expectTrue((await page.locator('pre.mat-code').nth(1).innerText()).includes('claude mcp add --transport http'), 'the line for Claude Code');
    await page.goto(BASE + '/Account/Tokens?q=' + encodeURIComponent(name));
    const row = page.locator('table.mat-table tbody tr', { hasText: name });
    expectEqual(await row.count(), 1, 'the token is listed');
    expectTrue((await row.innerText()).includes(secret.slice(0, 12)), 'with the start of its secret');
    expectTrue(!(await page.content()).includes(secret), 'the list never shows the whole secret');
  });

  if (!secret) {
    return;
  }

  await check('mcp: initialize names MatOS, tools/list has the tools with their annotations', async () => {
    const init = await call('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'e2e', version: '1' } });
    expectEqual(init.status, 200, 'initialize status ' + (init.text || ''));
    expectEqual(init.json.result.serverInfo.name, 'matos', 'server name');
    const list = await call('tools/list', {});
    const tools = Object.fromEntries(list.json.result.tools.map(t => [t.name, t]));
    for (const n of ['whoami', 'list_apps', 'get_app', 'search_store', 'list_jobs', 'get_job', 'list_backups', 'list_backup_plans', 'get_tasks', 'list_volumes', 'list_engines', 'get_update_state',
      'install_app', 'start_app', 'stop_app', 'restart_app', 'update_app', 'uninstall_app', 'backup_app', 'restore_backup', 'check_for_updates']) {
      expectTrue(tools[n], 'the tool ' + n);
    }
    expectEqual(tools.uninstall_app.annotations.destructiveHint, true, 'uninstall_app is destructive');
    expectEqual(tools.restore_backup.annotations.destructiveHint, true, 'restore_backup is destructive');
    expectEqual(tools.list_apps.annotations.readOnlyHint, true, 'list_apps only reads');
    expectTrue(tools.uninstall_app.inputSchema.properties.confirm, 'uninstall_app takes confirm');
  });

  await check('mcp: whoami, list_apps, get_app, search_store, list_jobs, get_tasks and get_update_state answer', async () => {
    const me = await tool('whoami');
    expectEqual(me.value.role, 'Admin', 'the role of the token');
    const apps = await tool('list_apps');
    const matdock = apps.value.find(a => a.catalogId === 'matdock');
    expectTrue(matdock, 'MatDock is among the apps');
    const details = await tool('get_app', { app: matdock.app });
    expectTrue(!details.error && details.value.engine === true, 'get_app: ' + details.text.slice(0, 200));
    const store = await tool('search_store', { query: 'file', limit: 5 });
    expectTrue(store.value.apps.length > 0, 'the store finds something');
    const jobs = await tool('list_jobs', { limit: 3 });
    expectTrue(Array.isArray(jobs.value), 'the jobs are a list');
    const tasks = await tool('get_tasks');
    expectTrue(!tasks.error && tasks.value.total > 0, 'the Task Manager has containers: ' + tasks.text.slice(0, 200));
    const updates = await tool('get_update_state');
    expectTrue(!updates.error && updates.value.version, 'the update state names the version');
  });

  await check('mcp: an engine is never removed, an unknown app and a missing backup are errors, nothing is queued', async () => {
    const before = (await tool('list_jobs', { limit: 1 })).value[0]?.id ?? 0;
    const matdock = (await tool('list_apps')).value.find(a => a.catalogId === 'matdock');
    const engine = await tool('uninstall_app', { app: matdock.app, confirm: true });
    expectTrue(engine.error && engine.text.includes('engine'), 'an engine stays: ' + engine.text);
    const nothing = await tool('get_app', { app: 'no-such-app' });
    expectTrue(nothing.error, 'an unknown app is an error');
    const restore = await tool('restore_backup', { backupId: 'matdock:0' });
    expectTrue(restore.error, 'a restore without a backup is an error');
    expectEqual((await tool('list_jobs', { limit: 1 })).value[0]?.id ?? 0, before, 'no job queued');
  });

  const appId = process.env.MATOS_E2E_MCP_APP;
  if (appId) {
    await check(`mcp: install_app installs ${appId} as a job, get_job follows it, uninstall_app asks for confirm and removes it`, async () => {
      const follow = async (jobId, minutes) => {
        const deadline = Date.now() + minutes * 60000;
        let offset = 0;
        let log = '';
        for (;;) {
          const job = (await tool('get_job', { id: jobId, offset })).value;
          log += job.log;
          offset = job.nextOffset;
          if (job.finished) {
            expectEqual(job.status, 'succeeded', `job ${jobId}: ${job.error || ''} ${log.split('\n').filter(Boolean).slice(-3).join(' | ')}`);
            return log;
          }
          expectTrue(Date.now() < deadline, `job ${jobId} did not end in ${minutes} minutes`);
          await new Promise(r => setTimeout(r, 2000));
        }
      };
      const started = await tool('install_app', { catalogId: appId, name: 'E2E MCP' });
      expectTrue(!started.error, 'install_app: ' + started.text);
      await follow(started.value.jobId, 8);
      const slug = started.value.app;
      const details = await tool('get_app', { app: slug });
      expectEqual(details.value.lifecycle, 'installed', 'the app is installed');
      const unconfirmed = await tool('uninstall_app', { app: slug });
      expectTrue(unconfirmed.error && unconfirmed.text.includes('confirm'), 'without confirm it asks for it: ' + unconfirmed.text);
      const removed = await tool('uninstall_app', { app: slug, confirm: true, deleteData: true, backupFirst: false });
      expectTrue(!removed.error, 'uninstall_app: ' + removed.text);
      await follow(removed.value.jobId, 6);
      expectTrue(!(await tool('list_apps')).value.some(a => a.app === slug), 'the app is gone');
    });
  }

  await check('mcp: the revoked token is refused at once', async () => {
    await page.goto(BASE + '/Account/Tokens?q=' + encodeURIComponent(name));
    await page.locator('table.mat-table tbody tr', { hasText: name }).locator('button[aria-label^="Revoke"]').click();
    await page.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
    await page.waitForLoadState('networkidle');
    await page.goto(BASE + '/Account/Tokens?q=' + encodeURIComponent(name));
    expectEqual(await page.locator('table.mat-table tbody tr', { hasText: name }).count(), 0, 'the token is gone from the list');
    const refused = await call('tools/call', { name: 'whoami', arguments: {} });
    expectEqual(refused.status, 401, 'a revoked token gets 401');
  });
}

// The log (docs/ARCHITECTURE.md "Logging"): a failed sign-in, an access token made and revoked are in the audit log with who did them, never their secrets;
// the filters of the log (level, area, a request), a line opened in full, the download as text and JSON lines, the settings saved and put back, the log of an
// app on its page; light, dark and on a phone. MATOS_E2E_ONLY=logs runs only that section.
async function logs(browser, page, signedIn, modes) {
  const stamp = Date.now();
  const wrongName = `e2e-logs-${stamp}@example.com`;
  const wrongPassword = `WrongPass-${stamp}-x`;
  const tokenName = `e2e logs ${stamp}`;
  let secret = null;
  const downloadOf = async url => {
    const response = await page.request.get(BASE + url);
    expectEqual(response.status(), 200, 'the download ' + url);
    return { type: response.headers()['content-type'] || '', disposition: response.headers()['content-disposition'] || '', text: await response.text() };
  };

  await check('logs: a failed sign-in is in the audit log with the name tried, never the password', async () => {
    const ctx = await browser.newContext();
    const other = await ctx.newPage();
    await other.goto(BASE + '/Account/Login?local=1');
    await other.fill('#Input_Username', wrongName);
    await other.fill('#Input_Password', wrongPassword);
    await Promise.all([other.waitForLoadState('load'), other.click('button[type=submit]')]);
    expectTrue(other.url().includes('/Account/Login'), 'the sign-in is refused');
    await ctx.close();

    await page.goto(BASE + '/Settings/Logs?view=audit&q=' + encodeURIComponent(wrongName));
    const row = page.locator('tr[data-action="signin.failed"]', { hasText: wrongName });
    expectEqual(await row.count(), 1, 'the failed sign-in is listed');
    expectTrue((await row.innerText()).includes('Failed'), 'as failed');
    const audit = await downloadOf(`/Settings/Logs?handler=Download&view=audit&q=${encodeURIComponent(wrongName)}&format=txt`);
    expectTrue(audit.text.includes('signin.failed ' + wrongName), 'the download names it: ' + audit.text.slice(0, 200));
    for (const view of ['', 'view=audit&']) {
      const found = await downloadOf(`/Settings/Logs?handler=Download&${view}q=${encodeURIComponent(wrongPassword)}&format=txt`);
      expectEqual(found.text.trim(), '', 'the password is nowhere in ' + (view || 'the log'));
    }
  });

  await check('logs: an access token made and revoked is in the audit log, its secret is nowhere', async () => {
    await page.goto(BASE + '/Account/TokenAdd');
    await page.fill('#Name', tokenName);
    await page.selectOption('#Days', '7');
    await Promise.all([page.waitForLoadState('load'), page.click('form.mat-form button[type=submit]')]);
    await page.locator('pre.mat-code').first().waitFor();
    secret = (await page.locator('pre.mat-code').first().innerText()).trim();
    await page.goto(BASE + '/Account/Tokens?q=' + encodeURIComponent(tokenName));
    await page.locator('table.mat-table tbody tr', { hasText: tokenName }).locator('button[aria-label^="Revoke"]').click();
    await page.locator('dialog.mat-dialog[open] .mat-btn--danger').click();
    await page.waitForLoadState('networkidle');

    await page.goto(BASE + '/Settings/Logs?view=audit&kind=token');
    expectTrue(await page.locator('tr[data-action="token.create"]', { hasText: tokenName }).count() >= 1, 'the token made is listed with its name');
    expectTrue(await page.locator('tr[data-action="token.revoke"]').count() >= 1, 'the revoke is listed');
    const whoCell = await page.locator('tr[data-action="token.create"]', { hasText: tokenName }).first().locator('td[data-label="Who"]').innerText();
    expectEqual(whoCell.trim(), USER, 'who made it');
    for (const view of ['', 'view=audit&']) {
      const found = await downloadOf(`/Settings/Logs?handler=Download&${view}q=${encodeURIComponent(secret.slice(4, 20))}&format=txt`);
      expectEqual(found.text.trim(), '', 'the secret is nowhere in ' + (view || 'the log'));
    }
  });

  await check('logs: the filters of the log: a level, the calls to the engines, the lines of one request', async () => {
    // A page that asks MatDock, so there is a call to show.
    await page.goto(BASE + '/Settings/Engines', { waitUntil: 'networkidle' });
    await page.goto(BASE + '/Settings/Logs?level=Warning');
    const levels = await page.locator('tr[data-log-line] td[data-label="Level"]').allInnerTexts();
    expectTrue(levels.every(l => ['Warning', 'Error', 'Critical'].includes(l.trim())), 'only warnings and errors: ' + levels.join(', '));
    await page.goto(BASE + '/Settings/Logs?area=web&q=' + encodeURIComponent('/Account/TokenAdd'));
    const line = page.locator('tr[data-log-line]').first();
    expectTrue(await line.count() === 1, 'the request of the token is in the log');
    expectTrue((await line.innerText()).includes('answered'), 'with its status');
    await page.goto(BASE + '/Settings/Logs?area=http');
    const calls = await page.locator('tr[data-log-line]').count();
    if (calls > 0) {
      const first = await page.locator('tr[data-log-line] td[data-label="Message"]').first().innerText();
      expectTrue(/answered \d{3} in \d+ ms|failed after|cancelled after/.test(first), 'a call names its status and time: ' + first);
      expectTrue(!first.includes('?'), 'never its query: ' + first);
    }
    // A line opened in full, then every line of its request.
    await page.goto(BASE + '/Settings/Logs?area=web&q=' + encodeURIComponent('/Account/TokenAdd'));
    await Promise.all([page.waitForURL(/\/Settings\/LogEntry/), page.locator('tr[data-log-line] td[data-label="Message"] a').first().click()]);
    expectEqual(await page.locator('[data-log-entry]').count(), 1, 'the line in full');
    await Promise.all([page.waitForURL(/request=/), page.click('a:has-text("All lines of this request")')]);
    expectTrue(await page.locator('tr[data-log-line]').count() >= 1, 'the lines of the request');
  });

  await check('logs: the download as text and as JSON lines', async () => {
    const text = await downloadOf('/Settings/Logs?handler=Download&area=web&format=txt');
    expectTrue(text.type.startsWith('text/plain'), 'text: ' + text.type);
    expectTrue(/attachment; filename=.?matos-log-/.test(text.disposition), 'a file: ' + text.disposition);
    expectTrue(/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}Z (TRACE|DEBUG|INFO |WARN |ERROR|CRIT ) web /m.test(text.text), 'lines of the web: ' + text.text.slice(0, 120));
    const json = await downloadOf('/Settings/Logs?handler=Download&area=web&format=jsonl');
    const lines = json.text.trim().split('\n');
    expectTrue(lines.length >= 1, 'lines');
    const first = JSON.parse(lines[0]);
    expectEqual(first.area, 'web', 'the area of a line');
    expectTrue(typeof first.message === 'string' && first.time, 'time and message');
  });

  await check('logs: the settings are saved, recorded and put back', async () => {
    await page.goto(BASE + '/Settings/Logs?view=settings');
    const before = { level: await page.inputValue('#Level'), keep: await page.inputValue('#KeepDays'), web: await page.inputValue('#area-web') };
    await page.selectOption('#Level', 'Debug');
    await page.fill('#KeepDays', '30');
    await page.locator('[data-log-areas] > summary').click();
    await page.selectOption('#area-web', 'Information');
    await Promise.all([page.waitForURL(/view=settings/), page.click('form[data-log-settings] button[type=submit]')]);
    expectEqual(await page.inputValue('#Level'), 'Debug', 'the level is kept');
    expectEqual(await page.inputValue('#KeepDays'), '30', 'the days are kept');
    expectEqual(await page.inputValue('#area-web'), 'Information', 'the level of an area is kept');
    await page.goto(BASE + '/Settings/Logs?view=audit&kind=settings');
    expectTrue(await page.locator('tr[data-action="settings.logs"]').count() >= 1, 'the change is in the audit log');
    // Back as they were.
    await page.goto(BASE + '/Settings/Logs?view=settings');
    await page.selectOption('#Level', before.level);
    await page.fill('#KeepDays', before.keep);
    await page.locator('[data-log-areas] > summary').click();
    await page.selectOption('#area-web', before.web);
    await Promise.all([page.waitForURL(/view=settings/), page.click('form[data-log-settings] button[type=submit]')]);
    expectEqual(await page.inputValue('#Level'), before.level, 'the level is back');
  });

  await check('logs: the page of an app shows what MatOS logged of it and who did what', async () => {
    await page.goto(BASE + '/Apps');
    const link = page.locator('a[href*="/Apps/Details?id="]').first();
    expectTrue(await link.count() === 1, 'an installed app');
    const id = new URL(await link.getAttribute('href'), BASE).searchParams.get('id');
    await page.goto(BASE + `/Apps/Details?id=${id}&tab=logs`);
    const section = page.locator('[data-app-activity]');
    expectEqual(await section.count(), 1, 'the section of the log of MatOS');
    const slug = await section.getAttribute('data-app-activity');
    expectTrue(await section.locator(`a[href="/Settings/Logs?app=${slug}"]`).count() === 1, 'the way to its whole log');
  });

  for (const [mode, options] of modes) {
    const { ctx, page: shown } = await signedIn(options);
    await check(`logs (${mode}): the log, the audit log, the settings and a line fit and have no inline style`, async () => {
      await shown.goto(BASE + '/Settings/Logs');
      const id = await shown.locator('tr[data-log-line]').first().getAttribute('data-log-line');
      await shown.goto(BASE + '/Settings/Logs?view=audit');
      const audit = await shown.locator('tr[data-audit-entry]').first().getAttribute('data-audit-entry');
      for (const url of ['/Settings/Logs', '/Settings/Logs?view=audit', '/Settings/Logs?view=settings', '/Settings/LogEntry?id=' + id, '/Settings/LogEntry?audit=' + audit]) {
        const response = await shown.goto(BASE + url, { waitUntil: 'networkidle' });
        expectEqual(response.status(), 200, url);
        await shown.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
        const wide = await shown.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px`);
        expectEqual(await shown.locator('[style]').count(), 0, url + ' elements with an inline style');
        if (process.env.MATOS_E2E_SHOTS) {
          await shown.screenshot({ path: `${process.env.MATOS_E2E_SHOTS}/logs-${mode}-${url.replace(/[^a-z0-9]+/gi, '-')}.png`, fullPage: true });
        }
      }
    });
    await ctx.close();
  }
}

// The notifications (docs/ARCHITECTURE.md "Notifications"): tests raised through the API show in the bell and in the notification center of the home screen,
// light, dark and on a phone: the panel of the bell (a sheet pulled down from the top on a phone), grouped by app as a stack that opens, a card marked read by
// its button, the keys and a swipe to the right, deleted by a long swipe to the left (the mouse, a touch on a phone) and brought back by Undo, Clear all and
// its Undo, a tap that opens the link in a window and reads it; the page /Notifications with its sliding rows and its Undo; the rules page; notify refuses a
// call without its token; with MatSMTP a test mail is accepted by MatSMTP. It clears what it made (MATOS_E2E_SHOTS=<folder> keeps pictures of the panel).
async function notifications(signedIn, modes) {
  const unreadOf = page => page.request.get(BASE + '/api/notifications?limit=100').then(r => r.json());
  const TEST = 'A test of your notifications';
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    const phone = mode === 'phone';
    const made = [];
    await check(`notifications (${mode}): the panel of the bell: a stack per app, read, swipes, Undo, Clear all, a tap opens the link`, async () => {
      await page.goto(BASE + '/', { waitUntil: 'networkidle' });
      const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
      const headers = { RequestVerificationToken: token };
      const before = await unreadOf(page);
      for (let i = 0; i < 3; i++) {
        const raised = await page.request.post(BASE + '/api/notifications/test', { headers });
        expectEqual(raised.status(), 200, 'the test is raised');
        expectTrue((await raised.json()).ok, 'it reached the person');
      }
      const after = await unreadOf(page);
      expectTrue(after.unread >= before.unread + 3, 'three more unread');
      const tests = after.items.filter(i => i.title === TEST).slice(0, 3);
      expectEqual(tests.length, 3, 'the newest are the tests');
      made.push(...tests.map(t => t.id));
      expectEqual(tests[0].app, 'matos', 'raised by MatOS');
      expectEqual(tests[0].icon, '/img/logo.svg', 'with the icon of MatOS');
      const [first, second, third] = tests.map(t => t.id);
      const state = async id => (await unreadOf(page)).items.find(i => i.id === id);

      await page.reload({ waitUntil: 'networkidle' });
      // A phone has no status bar and so no bell (the phone shows its own clock): the number is on the app MatOS in the dock, whose panel has the rest.
      const count = page.locator(phone ? '.os-dock__app--matos [data-os-bell-count]' : '[data-os-bell] [data-os-bell-count]');
      expectTrue(await count.isVisible(), phone ? 'the app MatOS shows a number' : 'the bell shows a number');
      const now = (await unreadOf(page)).unread;
      expectEqual(await count.innerText(), now > 99 ? '99+' : String(now), 'it counts the unread ones');
      const panel = page.locator('#os-notify');
      const cdp = phone ? await ctx.newCDPSession(page) : null;
      const touch = async (type, x, y) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: type === 'touchEnd' ? [] : [{ x, y }] });
      // a swipe of a card sideways: a finger on a phone, the mouse elsewhere
      const swipe = async (id, by) => {
        const box = await panel.locator(`[data-os-notify-id="${id}"] .os-notify__face`).boundingBox();
        const x = box.x + box.width / 2, y = box.y + box.height / 2, to = x + by * box.width;
        if (phone) {
          await touch('touchStart', x, y);
          for (let i = 1; i <= 10; i++) { await touch('touchMove', x + (to - x) * i / 10, y + i % 2); }
          await touch('touchEnd');
        } else {
          await page.mouse.move(x, y);
          await page.mouse.down();
          for (let i = 1; i <= 10; i++) { await page.mouse.move(x + (to - x) * i / 10, y); }
          await page.mouse.up();
        }
      };
      const tap = async loc => { if (phone) { await loc.tap(); } else { await loc.click(); } };
      const shot = async name => { if (process.env.MATOS_E2E_SHOTS) { await page.screenshot({ path: require('path').join(process.env.MATOS_E2E_SHOTS, `notify-${mode}-${name}.png`) }); } };
      const waitFor = async (what, test) => { for (let i = 0; i < 40; i++) { if (await test()) { return; } await page.waitForTimeout(150); } throw new Error('waited in vain: ' + what); };

      if (phone) {
        // pulled down from the top edge of the screen: a sheet that fills it
        await touch('touchStart', 195, 6);
        for (let y = 20; y <= 160; y += 20) { await touch('touchMove', 196, y); }
        await touch('touchEnd');
      } else {
        expectTrue(/unread/.test(await page.locator('[data-os-bell]').getAttribute('aria-label')), 'the bell says it in words');
        await page.click('[data-os-bell]');
        expectEqual(await page.locator('[data-os-bell]').getAttribute('aria-expanded'), 'true', 'the bell says the panel is open');
      }
      await panel.waitFor({ state: 'visible' });
      const group = panel.locator('[data-os-notify-group="matos"]');
      await group.waitFor({ timeout: 15000 });
      await page.waitForTimeout(400);
      const sheetBox = await panel.locator('.os-notify__sheet').boundingBox();
      const view = page.viewportSize();
      if (phone) {
        expectTrue(sheetBox.y <= 1 && sheetBox.height >= view.height - 2 && sheetBox.width >= view.width - 1, 'phone: the sheet fills the screen');
      } else {
        expectTrue(sheetBox.x + sheetBox.width <= view.width && sheetBox.x > view.width / 2 && sheetBox.y >= 30, 'the panel is at the right below the status bar');
      }
      expectTrue(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth) <= 0, 'nothing sideways');
      // the group of MatOS is a stack of the newest: a tap opens it
      expectTrue(await group.evaluate(g => g.classList.contains('is-stacked')), 'MatOS is a stack');
      expectEqual(await group.locator('.os-notify__card').count(), 1, 'one card of a stack shows');
      await shot('stack');
      await tap(group.locator('.os-notify__card.is-stack .os-notify__main'));
      await panel.locator(`[data-os-notify-id="${third}"]`).waitFor();
      expectTrue(await group.locator('.os-notify__card').count() >= 3, 'opened, every card shows');
      expectTrue(await panel.locator(`[data-os-notify-id="${first}"].is-unread`).isVisible(), 'unread is marked');
      await shot('open');

      // read: its button (on hover) or a swipe to the right; and unread again by the key R
      if (phone) {
        await swipe(first, 0.45);
      } else {
        await panel.locator(`[data-os-notify-id="${first}"]`).hover();
        await panel.locator(`[data-os-notify-id="${first}"] .os-notify__acts [data-os-notify-read]`).click();
      }
      await waitFor('read on the server', async () => (await state(first)).read === true);
      expectEqual(await panel.locator(`[data-os-notify-id="${first}"].is-unread`).count(), 0, 'read in the panel');
      // the bell follows at once, with the number of the server (a notification of the watchers may come meanwhile)
      await waitFor('the bell follows at once', async () => { const n = (await unreadOf(page)).unread; return await count.innerText() === (n > 99 ? '99+' : String(n)); });
      if (!phone) {
        await panel.locator(`[data-os-notify-id="${first}"] .os-notify__main`).focus();
        await page.keyboard.press('r');
        await waitFor('unread again by the key R', async () => (await state(first)).read === false);
        await swipe(first, 0.45);
        await waitFor('read by a swipe to the right', async () => (await state(first)).read === true);
      }

      // a long swipe to the left deletes it at once; the toast brings it back
      await swipe(second, -0.8);
      await waitFor('deleted on the server', async () => !(await state(second)));
      await panel.locator('[data-os-notify-toast]').waitFor({ state: 'visible' });
      await shot('undo');
      expectEqual(await panel.locator(`[data-os-notify-id="${second}"]`).count(), 0, 'gone from the panel');
      // a person's tap comes a moment later: Chromium gives no click to a synthetic tap a few milliseconds after the synthetic swipe
      await page.waitForTimeout(400);
      await tap(panel.locator('[data-os-notify-undo]'));
      await waitFor('back after Undo', async () => !!(await state(second)));
      await panel.locator(`[data-os-notify-id="${second}"]`).waitFor();

      // Clear all, nothing asks; the empty state; Undo brings every one back. It clears every notification of the account, so the token the server
      // answered undoes it in the end whatever fails before the Undo of the panel.
      const all = (await unreadOf(page)).items.length;
      const clearing = page.waitForResponse(r => r.url().endsWith('/api/notifications/clear') && r.request().method() === 'POST');
      await tap(panel.locator('[data-os-notify-clearall]'));
      const undoToken = (await (await clearing).json()).undo;
      let undone = false;
      try {
        expectTrue(!!undoToken, 'the clear answers its undo');
        await panel.locator('[data-os-notify-empty]').waitFor({ state: 'visible' });
        expectTrue(/No notifications/.test(await panel.locator('[data-os-notify-empty]').innerText()), 'it says so');
        await waitFor('all cleared on the server', async () => (await unreadOf(page)).items.length === 0);
        expectTrue(await count.isHidden(), 'no number when nothing is unread');
        // nothing left to stand on: the focus is on Undo
        expectTrue(await page.evaluate(() => document.activeElement && document.activeElement.hasAttribute('data-os-notify-undo')), 'the focus on Undo');
        await shot('empty');
        await tap(panel.locator('[data-os-notify-undo]'));
        await waitFor('all back after Undo', async () => (await unreadOf(page)).items.length === all);
        undone = true;
      } finally {
        if (!undone && undoToken) { await page.request.post(BASE + '/api/notifications/restore', { headers, data: { undo: undoToken } }); }
      }
      await group.waitFor();

      // the filter Unread shows the unread ones and only them
      await tap(panel.locator('[data-os-notify-show="unread"]'));
      await panel.locator('[data-os-notify-show="unread"][aria-pressed="true"]').waitFor();
      expectEqual(await panel.locator(`[data-os-notify-id="${first}"]`).count(), 0, 'a read one is not under Unread');
      const shownIds = await panel.locator('[data-os-notify-id]').evaluateAll(cards => cards.map(c => Number(c.getAttribute('data-os-notify-id'))));
      expectTrue(shownIds.length > 0, 'the unread ones are there');
      const listed = (await unreadOf(page)).items;
      expectTrue(shownIds.every(id => listed.some(i => i.id === id && !i.read)), 'every card under Unread is unread');
      await tap(panel.locator('[data-os-notify-show="all"]'));

      // a tap on a card opens its link in a window and reads it; the panel makes way
      await group.waitFor();
      if (await group.evaluate(g => g.classList.contains('is-stacked'))) { await tap(group.locator('.os-notify__card.is-stack .os-notify__main')); }
      await tap(panel.locator(`[data-os-notify-id="${third}"] .os-notify__main`));
      await panel.waitFor({ state: 'hidden' });
      await page.locator('.os-window.is-active iframe').waitFor({ timeout: 15000 });
      expectTrue(/\/Notifications/.test(await page.locator('.os-window.is-active iframe').getAttribute('src')), 'its link opened in a window');
      await waitFor('read by the tap', async () => (await state(third)).read === true);

      // Escape (the keys) and the X (a phone) close it
      await page.locator('.os-window.is-active [data-win-close]:visible').first().click();
      if (phone) {
        await page.locator('.os-dock__app--matos').tap();
        await page.locator('#os-center [data-os-notify]').tap();
        await panel.waitFor({ state: 'visible' });
        await page.locator('[data-os-notify-close]').tap();
      } else {
        await page.click('[data-os-bell]');
        await panel.waitFor({ state: 'visible' });
        await page.keyboard.press('Escape');
      }
      await panel.waitFor({ state: 'hidden' });
    });

    await check(`notifications (${mode}): the page /Notifications: grouped, a row read and deleted by its options, Undo`, async () => {
      const id = made[0];
      await page.goto(BASE + '/Notifications', { waitUntil: 'networkidle' });
      await page.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
      expectEqual(await page.locator('h1').count(), 1, 'one h1');
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `the center scrolls sideways by ${wide}px`);
      expectEqual(await page.locator('[data-notification-group="matos"]').count(), 1, 'the group of MatOS');
      const row = page.locator(`[data-notification="${id}"]`);
      expectTrue(await row.isVisible(), 'the test is in the list');
      // a row's options, what a swipe shows: Read or Unread at the start (the Right arrow on the row), Delete at the end (the More button the toolkit adds)
      const option = async action => {
        if (action === 'delete') {
          await page.locator(`[data-notification="${id}"] .mat-item__more`).click();
        } else {
          await page.locator(`[data-notification="${id}"] .mat-item__main`).focus();
          await page.keyboard.press('ArrowRight');
        }
        await Promise.all([page.waitForNavigation(), page.locator(`[data-notification="${id}"] [data-item-action="${action}"]`).click()]);
      };
      const wasRead = !(await row.evaluate(r => r.classList.contains('is-unread')));
      await option(wasRead ? 'unread' : 'read');
      expectEqual(await page.locator(`[data-notification="${id}"].is-unread`).count(), wasRead ? 1 : 0, 'read or unread by its option');
      await option('delete');
      expectEqual(await page.locator(`[data-notification="${id}"]`).count(), 0, 'gone after Delete');
      await page.locator('[data-notification-undo]').waitFor();
      await Promise.all([page.waitForNavigation(), page.locator('[data-notification-undo] button[type=submit]').click()]);
      expectEqual(await page.locator(`[data-notification="${id}"]`).count(), 1, 'back after Undo');
    });

    // what the checks made goes again
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue().catch(() => '');
    for (const id of made) { await page.request.delete(BASE + '/api/notifications/' + id, { headers: { RequestVerificationToken: token } }); }
    await ctx.close();
  }

  const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
  await check('notifications: notify refuses a call without its token, and the list of a person needs a sign-in', async () => {
    const anonymous = await page.context().browser().newContext();
    const none = await anonymous.request.post(BASE + '/api/notify', { data: { title: 'x' } });
    expectEqual(none.status(), 401, 'no token');
    const wrong = await anonymous.request.post(BASE + '/api/notify', { headers: { Authorization: 'Bearer mon_1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' }, data: { title: 'x' } });
    expectEqual(wrong.status(), 401, 'a made-up token');
    const list = await anonymous.request.get(BASE + '/api/notifications', { maxRedirects: 0 });
    expectTrue(list.status() !== 200, 'the list is not open without a sign-in');
    await anonymous.close();
  });

  await check('notifications: a change of the center needs the token of the page, answers the unread count, and an undo names no rows', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    const before = await unreadOf(page);
    const forged = await page.request.post(BASE + '/api/notifications/clear');
    expectEqual(forged.status(), 400, 'no anti-forgery token, nothing cleared');
    expectEqual((await unreadOf(page)).items.length, before.items.length, 'everything still there');
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    const bogus = await page.request.post(BASE + '/api/notifications/restore', { headers: { RequestVerificationToken: token }, data: { undo: '12345' } });
    expectEqual(bogus.status(), 200, 'the restore answers');
    const answer = await bogus.json();
    expectEqual(answer.changed, 0, 'a token of no clear brings nothing back');
    expectEqual(typeof answer.unread, 'number', 'with the unread count');
  });

  await check('notifications: the rules are saved, push waits for https, the test of the rules lands in the center', async () => {
    await page.goto(BASE + '/Account/Notifications', { waitUntil: 'networkidle' });
    expectEqual(await page.locator('h1').count(), 1, 'one h1');
    expectTrue(await page.locator('input[name="Input.MailKinds"]').count() >= 1, 'a tick per kind and channel');
    await page.check('#Input_QuietOn');
    await page.fill('#Input_QuietFrom', '23:00');
    await page.fill('#Input_QuietTo', '06:30');
    await Promise.all([page.waitForNavigation(), page.click('form[data-notification-rules] button[type=submit]')]);
    expectTrue(await page.locator('.mat-toast').count() >= 1, 'a toast says they are saved');
    expectEqual(await page.inputValue('#Input_QuietFrom'), '23:00', 'the quiet hours are kept');
    await page.uncheck('#Input_QuietOn');
    await Promise.all([page.waitForNavigation(), page.click('form[data-notification-rules] button[type=submit]')]);
    if (!BASE.startsWith('https:')) {
      expectTrue(/need MatOS on https/.test(await page.locator('main').innerText()), 'push says it needs https');
    }
    const before = (await unreadOf(page)).unread;
    await Promise.all([page.waitForNavigation(), page.click('form[action*="handler=Test"]:not([action*="TestMail"]) button')]);
    const after = await unreadOf(page);
    expectEqual(after.unread, before + 1, 'the test is there');
    for (const item of after.items.filter(i => i.title === 'A test of your notifications')) {
      await page.goto(BASE + '/Notifications');
      await Promise.all([page.waitForNavigation(), page.locator(`[data-notification="${item.id}"] button[aria-label^="Clear"]`).click()]);
    }
  });

  await page.goto(BASE + '/Account/Notifications', { waitUntil: 'networkidle' });
  if (await page.locator('form[action*="handler=TestMail"]').count() === 0) {
    console.log('  skip  no MatSMTP: the test mail is not offered');
  } else {
    await check('notifications: with MatSMTP a test mail is accepted by MatSMTP', async () => {
      await Promise.all([page.waitForNavigation({ timeout: 60000 }), page.click('form[action*="handler=TestMail"] button')]);
      const said = (await page.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | ');
      expectTrue(/MatSMTP accepted the mail to/.test(said), 'MatSMTP took it: ' + said);
    });
  }
  await ctx.close();
}

// Settings, Updates as one page (docs/ARCHITECTURE.md "Settings, Updates", "The updates of the apps"): the summary on top with Update all and Check now, a
// folding block each for MatOS, this computer, the apps and the automatic updates (a block opens and closes, one with something waiting is open); Check now
// really asks MatDock (read only) and every app gets its state; a simulated update of three apps and a simulated Update all (Development only, nothing is
// touched) show their progress, light, dark and on a phone; the Update of one app posts and its job appears (an app with nothing new: MATOS_E2E_UPDATE_APP
// names it, else the first app that is up to date and no engine; the engine pulls, finds nothing newer and changes nothing); the page of an app shows its
// updates and keeps its own choice (put back as it was).
// The page of an app (docs/ARCHITECTURE.md "The page of an app"): its head (icon, name, state, the everyday buttons, the menu with Uninstall last), the
// figures and cards of the Overview, every tab of an administrator, light, dark, on a phone and in a window of the home screen. It changes nothing.
// Before you install (owner 2026-12-04): the questions, the choices for the home screen (home.extras: Matgate's quick connect apps) and where the app keeps its
// data are in sight before the Install button, not folded; light, dark and on a phone. Nothing is installed. MATOS_E2E_ONLY=install runs only this section.
async function installChoices(signedIn, modes) {
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    await check(`before you install (${mode}): Matgate's quick connect apps and its volumes in sight`, async () => {
      await page.goto(BASE + '/Store/Install?id=matgate', { waitUntil: 'networkidle' });
      const card = page.locator('[data-install-choices]');
      expectTrue(await card.isVisible(), 'the card Before you install');
      const extra = card.locator('[data-home-extras] input[name="HomeExtras"][value="quick-connect"]');
      expectEqual(await extra.count(), 1, 'the choice of the quick connect apps');
      expectTrue(await extra.isChecked(), 'ticked by default');
      expectTrue((await card.locator('[data-home-extras]').innerText()).includes('Terminal'), 'it says what they are');
      expectTrue(await card.locator('[data-storage]').isVisible(), 'where it keeps its data, not folded');
      expectTrue(await card.locator('select[data-folder]').count() >= 1, 'every volume of the app with its choice');
      expectEqual(await page.locator('details[data-storage]').count(), 0, 'no fold Storage any more');
      expectTrue(await card.locator('button[type=submit]').last().isVisible(), 'the Install button below the choices');
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `it scrolls sideways by ${wide}px`);
      expectEqual(await page.locator('[style]').count(), 0, 'elements with an inline style');
    });
    await ctx.close();
  }
}

// Networks (docs/ARCHITECTURE.md "Networks", owner 2026-12-04): Settings, Networks (the network of all apps first, the tools, the note that only direct paths
// are governed, who sees whom) and the tab Network of an app (its networks, whom it reaches, the boxes, or the note of an engine), light, dark and on a phone.
// With MatDock apiVersion 14 a throwaway group is made, offered on the store page before the install, renamed and removed again; without it the page says
// MatDock must be updated. The networks of the apps of the dev stack are never changed. MATOS_E2E_ONLY=networks runs only this section.
async function networks(signedIn, modes) {
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    await check(`networks (${mode}): Settings, Networks lists All apps first, says what it governs and who sees whom`, async () => {
      const response = await page.goto(BASE + '/Settings/Networks', { waitUntil: 'networkidle' });
      expectEqual(response.status(), 200, 'status');
      expectEqual(await page.locator('h1').count(), 1, 'one h1');
      const rows = page.locator('[data-network-row]');
      expectTrue(await rows.count() >= 1, 'a row at least');
      expectTrue((await rows.first().innerText()).includes('All apps'), 'All apps first');
      expectEqual(await page.locator('[data-networks] input[name="q"]').count(), 1, 'the search of the toolbar');
      expectTrue((await page.locator('.mat-alert--info').first().innerText()).includes('directly'), 'only direct paths, said plainly');
      expectTrue(await page.locator('#networks-sees').isVisible(), 'who sees whom');
      for (const cell of await page.locator('[data-network-row] td').all()) {
        expectTrue((await cell.getAttribute('data-label')) !== null || (await cell.getAttribute('class') || '').includes('mat-table__cell-actions'), 'a data-label on every cell');
      }
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `it scrolls sideways by ${wide}px`);
      expectEqual(await page.locator('[style]').count(), 0, 'elements with an inline style');
    });
    await check(`networks (${mode}): the tab Network of an app shows its networks, whom it reaches and its choice`, async () => {
      await page.goto(BASE + '/Apps', { waitUntil: 'networkidle' });
      const links = [...new Set(await page.locator('a[href^="/Apps/Details?id="]').evaluateAll(a => a.map(x => x.getAttribute('href'))))];
      expectTrue(links.length > 0, 'an installed app');
      let seen = false;
      for (const link of links.slice(0, 6)) {
        await page.goto(BASE + link + '&tab=network', { waitUntil: 'networkidle' });
        const tabs = (await page.locator('.mat-tabs .mat-tab').allInnerTexts()).map(t => t.replace(/\s+/g, ' ').trim());
        expectTrue(tabs.some(t => t.startsWith('Network')), `the tab Network: ${tabs.join(', ')}`);
        const tab = page.locator('[data-app-network]');
        expectTrue(await tab.isVisible(), 'the tab is drawn');
        if (await tab.locator('[data-network-list]').count()) {
          expectTrue(await tab.locator('[data-network-list] tbody tr').count() >= 1, 'at least one network');
          expectTrue((await tab.locator('[data-network-reach]').innerText()).includes('MatOS'), 'MatOS reaches it');
        }
        const form = tab.locator('[data-network-form]');
        if (await form.count()) {
          expectEqual(await form.locator('[data-network="all"]').count(), 1, 'the box All apps');
          expectEqual(await form.locator('[data-network="own"]').count(), 1, 'the box Only the system');
          expectTrue(await form.locator('input[type=checkbox]:checked').count() >= 1, 'a network is chosen');
          seen = true;
        } else {
          expectTrue(await tab.locator('[data-network-core], [data-network-unavailable], .mat-empty').count() >= 1, 'it says why it cannot be changed here');
        }
        const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${link} scrolls sideways by ${wide}px`);
        expectEqual(await page.locator('[style]').count(), 0, 'elements with an inline style');
        if (seen) { break; }
      }
    });
    await ctx.close();
  }

  const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
  await page.goto(BASE + '/Settings/Networks', { waitUntil: 'networkidle' });
  if (await page.locator('[data-networks-unavailable]').count()) {
    await check('networks: without MatDock apiVersion 14 no group is offered and the page says why', async () => {
      expectTrue((await page.locator('[data-networks-unavailable]').innerText()).includes('MatDock'), 'it names MatDock');
      expectEqual(await page.locator('[data-network-new]').count(), 0, 'no New group');
    });
    await ctx.close();
    return;
  }

  const name = 'E2E ' + Date.now().toString(36);
  let id = null;
  try {
    await check('networks: a throwaway group is made, offered before an install, renamed and removed', async () => {
      await page.goto(BASE + '/Settings/NetworkEdit', { waitUntil: 'networkidle' });
      await page.fill('#Name', name);
      await Promise.all([page.waitForURL(u => u.pathname === '/Settings/Networks'), page.locator('[data-network-group-form] button[type=submit]').first().click()]);
      const row = page.locator('[data-network-row]', { hasText: name });
      expectEqual(await row.count(), 1, 'the group in the list');
      const network = await row.getAttribute('data-network-row');
      expectTrue(/-net-e2e-/.test(network), 'its network: ' + network);
      id = network.replace(/^.*-net-/, '');
      expectTrue((await row.innerText()).includes('None yet'), 'no app in it');

      // The store offers it before the install (nothing is installed).
      await page.goto(BASE + '/Store/Install?id=matfile', { waitUntil: 'networkidle' });
      const choice = page.locator('[data-install-choices] [data-networks]');
      if (await choice.count()) {
        expectTrue(await choice.locator('[data-network="all"]').isChecked(), 'All apps ticked by default');
        expectEqual(await choice.locator(`[data-network="g:${id}"]`).count(), 1, 'the group offered');
      }

      // Renamed: the network stays.
      await page.goto(BASE + '/Settings/NetworkEdit?id=' + id, { waitUntil: 'networkidle' });
      await page.fill('#Name', name + ' 2');
      await Promise.all([page.waitForURL(u => u.pathname === '/Settings/Networks'), page.locator('[data-network-group-form] button[type=submit]').first().click()]);
      expectEqual(await page.locator(`[data-network-row="${network}"]`, { hasText: name + ' 2' }).count(), 1, 'renamed, the same network');

      // Removed (it is empty), after the question.
      await page.goto(BASE + '/Settings/NetworkEdit?id=' + id, { waitUntil: 'networkidle' });
      await page.click('[data-network-delete]');
      expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
      await Promise.all([page.waitForURL(u => u.pathname === '/Settings/Networks'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      expectEqual(await page.locator(`[data-network-row="${network}"]`).count(), 0, 'the group is gone');
      id = null;
    });
  } finally {
    if (id) {
      // What the check left: removed through the form, without asking.
      await page.goto(BASE + '/Settings/NetworkEdit?id=' + id).catch(() => {});
      await page.evaluate(() => { const b = document.querySelector('[data-network-delete]'); if (b) { b.removeAttribute('data-confirm'); b.click(); } }).catch(() => {});
      await page.waitForTimeout(1500);
    }
  }

  await ctx.close();
}

// MATOS_E2E_ONLY=apppage runs only this section; MATOS_E2E_SHOTS=<folder> keeps pictures.
async function appPage(signedIn, modes) {
  const shots = process.env.MATOS_E2E_SHOTS || '';
  const shot = async (page, name) => { if (shots) { await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); } };
  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    let href = null;
    await check(`the page of an app (${mode}): its head, the figures, the cards and the menu`, async () => {
      await page.goto(BASE + '/Apps', { waitUntil: 'networkidle' });
      const links = [...new Set(await page.locator('a[href^="/Apps/Details?id="]').evaluateAll(a => a.map(x => x.getAttribute('href'))))];
      expectTrue(links.length > 0, 'an installed app');
      // an app of the person's own (it can be uninstalled) shows the most; an engine will do
      for (const link of links) {
        await page.goto(BASE + link, { waitUntil: 'networkidle' });
        href = href || link;
        if (await page.locator('[data-app-uninstall]').count()) { href = link; break; }
      }
      await page.goto(BASE + href, { waitUntil: 'networkidle' });
      expectEqual(await page.locator('h1').count(), 1, 'one h1');
      expectTrue(await page.locator('.mv-apphero h1').isVisible(), 'the name in the head');
      expectEqual(await page.locator('.mv-apphero .mat-pill').count(), 1, 'its state in the head');
      const tabs = (await page.locator('.mat-tabs .mat-tab').allInnerTexts()).map(t => t.replace(/\s+/g, ' ').trim());
      for (const tab of ['Overview', 'Backups', 'Storage', 'Logs', 'Sharing', 'Compose']) { expectTrue(tabs.some(t => t.startsWith(tab)), `the tab ${tab}: ${tabs.join(', ')}`); }
      expectTrue(await page.locator('[data-app-glance] .mv-stat').count() >= 2, 'the figures at a glance');
      expectTrue(await page.locator('#app-about').isVisible(), 'the card About this app');
      expectTrue(await page.locator('#app-containers').isVisible(), 'the card Containers');
      const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `it scrolls sideways by ${wide}px`);
      expectEqual(await page.locator('[style]').count(), 0, 'elements with an inline style');
      await shot(page, `app-page-${mode}`);
      // the menu: what is not everyday, Uninstall last and apart
      await page.click('[data-menu-toggle="app-more"]');
      const menu = page.locator('#app-more');
      expectTrue(await menu.isVisible(), 'the menu opens');
      expectTrue(await menu.locator('a[href^="/Apps/Share?id="]').isVisible(), 'Share a link');
      if (await menu.locator('[data-app-uninstall]').count()) {
        expectEqual(await menu.locator('.mat-menu__item').last().getAttribute('data-app-uninstall'), '', 'Uninstall is the last entry');
        expectEqual(await menu.locator('.mat-menu__sep + [data-app-uninstall]').count(), 1, 'apart from the rest');
      }
      if (shots) { await page.waitForTimeout(400); await page.screenshot({ path: `${shots}/app-page-menu-${mode}.png` }); }
      await page.keyboard.press('Escape');
      expectTrue(!(await menu.isVisible()), 'Escape closes it');
    });
    if (!href) { await ctx.close(); continue; }
    await check(`the page of an app (${mode}): every tab opens as itself`, async () => {
      const wanted = { updates: '#app-updates', backups: 'main .mat-table, main .mat-empty', storage: '[data-app-storage], main .mat-empty', logs: '[data-app-logs] pre.mv-log', sharing: 'main .mat-table, main .mat-empty', files: 'main .mat-card' };
      for (const [tab, selector] of Object.entries(wanted)) {
        const response = await page.goto(BASE + href + '&tab=' + tab, { waitUntil: 'networkidle' });
        expectEqual(response.status(), 200, tab + ' status');
        const active = await page.locator('.mat-tabs .mat-tab.is-active, .mat-tabs .mat-tab[aria-current="page"]').first().getAttribute('href');
        expectEqual(new URL(BASE + active).searchParams.get('tab'), tab, tab + ' is the active tab');
        expectTrue(await page.locator(selector).first().isVisible(), tab + ': ' + selector);
        const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${tab} scrolls sideways by ${wide}px`);
        await shot(page, `app-page-${tab}-${mode}`);
      }
      // the tab Storage: every place of its data with the volume and its size, and the way to change it (owner 2026-12-04)
      await page.goto(BASE + href + '&tab=storage', { waitUntil: 'networkidle' });
      if (await page.locator('[data-app-storage]').count()) {
        const cells = await page.locator('[data-app-storage] tbody tr').first().locator('td').evaluateAll(t => t.map(c => c.getAttribute('data-label')));
        expectEqual(cells.join(','), 'What,Where,Size,Free', 'a row names what, where, its size and the free space');
      }
      expectTrue(await page.locator('[data-app-storage-actions] a[href^="/Apps/Folders?id="]').isVisible(), 'Change where leads to Data folders');
      // the figure of the updates leads to its tab
      await page.goto(BASE + href, { waitUntil: 'networkidle' });
      await Promise.all([page.waitForURL(/tab=updates/), page.click('[data-app-glance-updates]')]);
    });
    if (mode !== 'phone') {
      await check(`the page of an app (${mode}) in a window of the home screen: its head, the tabs a segmented control`, async () => {
        await page.goto(BASE + '/', { waitUntil: 'networkidle' });
        await page.evaluate(h => { location.hash = '#' + h; }, href);
        const frame = page.frameLocator('.os-window.is-active .os-window__frame');
        await frame.locator('.mv-apphero h1').waitFor({ timeout: 15000 });
        expectTrue(/mv-in-window/.test(await frame.locator('html').getAttribute('class') || ''), 'the page knows it is in the window');
        // a segmented control: the tabs in a tray of their own with rounded corners (a flex item, so its display reads flex)
        const tray = await frame.locator('.mat-tabs').evaluate(t => ({ pad: getComputedStyle(t).paddingTop, radius: parseFloat(getComputedStyle(t).borderTopLeftRadius) }));
        expectTrue(tray.pad === '3px' && tray.radius > 0, 'the tabs are a segmented control: ' + JSON.stringify(tray));
        const wide = await frame.locator('html').evaluate(h => h.scrollWidth - h.clientWidth);
        expectTrue(wide <= 1, `the window scrolls sideways by ${wide}px`);
        if (shots) { await page.waitForTimeout(600); await page.screenshot({ path: `${shots}/app-page-window-${mode}.png` }); }
      });
    }
    await ctx.close();
  }
}

async function appUpdates(signedIn, modes) {
  const shots = process.env.MATOS_E2E_SHOTS || '';
  const shot = async (page, name) => { if (shots) { await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); } };
  const theme = async (page, mode) => page.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
  const token = page => page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const idle = async page => {
    for (let i = 0; i < 150; i++) {
      const v = await page.request.get(BASE + '/api/updates/screen').then(r => r.json());
      const html = await page.request.get(BASE + '/Settings/Updates').then(r => r.text());
      if (!v.active && !/data-apps-progress|data-apps-checking|data-app-state="(updating|queued)"/.test(html)) { return; }
      await page.waitForTimeout(2000);
    }
    throw new Error('an update still runs');
  };
  const open = async (page, id) => {
    const block = page.locator('#' + id);
    if (!(await block.evaluate(d => d.open))) { await block.locator(':scope > summary').click(); }
    return block;
  };

  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    if (mode === 'light') {
      await check('Settings, Updates: the summary, Update all and Check now on top, a folding block each below', async () => {
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        await idle(page);
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        const headline = await page.locator('[data-upd-headline]').innerText();
        expectTrue(/^(Everything is up to date|MatOS and your apps are up to date|\d+ updates? available|An update did not work|Not everything could be checked|This computer needs a restart|.+ needs a restart|\d+ computers need a restart|Not checked yet)$/.test(headline), 'the headline: ' + headline);
        // the summary never says "up to date" over a block that says otherwise
        const blockStates = await page.locator('.mv-upd-blocks [data-upd-state]').evaluateAll(s => s.map(e => e.getAttribute('data-upd-state')));
        if (blockStates.some(s => /^(failed|unsure)$/.test(s))) { expectTrue(!/up to date/.test(headline), 'a failed or unchecked block is not called up to date: ' + headline); }
        const all = page.locator('button[data-update-all]');
        if (await all.count()) {
          expectEqual(await all.count(), 1, 'Update all when something waits');
          expectTrue(await all.evaluate(b => b.classList.contains('mat-btn--primary')), 'and it is the one primary button');
          expectTrue(/^Update everything that waits\?/.test(await all.getAttribute('data-confirm')), 'it asks first, saying the order');
        } else {
          expectTrue(!/available/.test(headline), 'no Update all only when nothing waits');
        }
        expectEqual(await page.locator('[data-app-command="check-updates"]').count(), 1, 'one Check now');
        expectEqual(await page.locator('.mat-btn--primary:visible').count(), await all.count(), 'no other primary button');
        // a block per node after this computer's (docs/ARCHITECTURE.md "The updates of this computer"): its name, its state; none without a node
        const nodeBlocks = await page.locator('[data-node-updates]').evaluateAll(els => els.map(e => ({ id: e.id, node: e.getAttribute('data-node-updates'), name: e.getAttribute('data-node-name') })));
        const nodesListed = await page.request.get(BASE + '/Settings/Nodes').then(r => r.text()).then(t => (t.match(/href="\/Settings\/Node\?id=\d+"/g) || []).length);
        expectTrue(nodeBlocks.length <= nodesListed, `a block per node, no more (${nodeBlocks.length} blocks, ${nodesListed} on Settings, Nodes with this machine)`);
        for (const node of nodeBlocks) {
          expectEqual(node.id, 'upd-node-' + node.node, 'the id of the block of ' + node.name);
          expectEqual((await page.locator('#' + node.id + ' .mv-upd-sum__title').innerText()).trim(), node.name, 'the block names the node');
          expectEqual(await page.locator('#' + node.id + '[data-host-updates]').count(), 0, 'only this computer is data-host-updates');
          console.log(`      node ${node.name}: ${await page.locator('#' + node.id + ' > summary [data-upd-state]').getAttribute('data-upd-state')}`);
        }
        if (nodeBlocks.length) {
          const order = await page.locator('.mv-upd-blocks > details').evaluateAll(els => els.map(e => e.id));
          expectTrue(order.indexOf('upd-host') < order.indexOf(nodeBlocks[0].id) && order.indexOf(nodeBlocks[nodeBlocks.length - 1].id) < order.indexOf('upd-apps'), 'this computer first, then the nodes, then the apps: ' + order.join(', '));
        }
        for (const id of ['upd-matos', 'upd-host', ...nodeBlocks.map(n => n.id), 'upd-apps', 'upd-auto']) {
          const block = page.locator('#' + id);
          expectEqual(await block.count(), 1, 'the block ' + id);
          const state = await block.locator(':scope > summary [data-upd-state]').getAttribute('data-upd-state').catch(() => null);
          const wasOpen = await block.evaluate(d => d.open);
          if (state && /^(waiting|failed|updating|queued|restart)$/.test(state)) { expectTrue(wasOpen, id + ' opens by itself: ' + state); }
          await block.locator(':scope > summary').click();
          expectEqual(await block.evaluate(d => d.open), !wasOpen, id + ' opens and closes');
          await block.locator(':scope > summary').click();
        }
        await open(page, 'upd-apps');
        const rows = page.locator('[data-app-updates] [data-app-update]');
        expectTrue(await rows.count() > 0, 'the installed apps and engines are listed');
        expectEqual(await page.locator('[data-app-updates] [data-app-update] form[action*="handler=AppUpdate"] button').count(), await rows.count(), 'every app has its own Update');
        // the choice for Update selected: the bar shows with the first one chosen
        expectTrue(await page.locator('[data-bulk-bar]').isHidden(), 'no bar while nothing is chosen');
        await rows.first().locator('input[data-select-row]').check();
        expectTrue(await page.locator('[data-bulk-bar]').isVisible(), 'the bar of Update selected shows');
        expectEqual(await page.locator('[data-bulk-count]').innerText(), '1', 'and counts');
        await rows.first().locator('input[data-select-row]').uncheck();
        for (const [name, scheme, viewport] of [['light', 'light', null], ['dark', 'dark', null], ['phone', 'light', { width: 390, height: 844 }]]) {
          if (viewport) { await page.setViewportSize(viewport); }
          await theme(page, scheme);
          await shot(page, `updates-${name}`);
          if (viewport) {
            expectTrue(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'nothing scrolls sideways on a phone');
            // a row reads top-down: its state and Update right under its words, above its Details, also with Details open
            const first = rows.first();
            await first.locator('.mv-upd-app__more > summary').click();
            const [end, more] = await Promise.all([first.locator('.mv-upd-app__end').boundingBox(), first.locator('.mv-upd-app__more').boundingBox()]);
            expectTrue(end.y + end.height <= more.y + 1, `the state and Update stay above an open Details (${Math.round(end.y)} / ${Math.round(more.y)})`);
            await shot(page, 'updates-phone-open');
            await first.locator('.mv-upd-app__more > summary').click();
            await page.setViewportSize({ width: 1280, height: 900 });
          }
        }
        await theme(page, 'light');
      });

      await check('updates of the apps: Check now asks MatOS, this computer and MatDock, every app gets its state in plain words', async () => {
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        await Promise.all([page.waitForNavigation(), page.locator('[data-app-command="check-updates"]').click()]);
        // the looks run as jobs; the page follows them and ends with the time it looked
        await page.waitForFunction(() => !document.querySelector('[data-apps-checking]') && document.querySelector('[data-apps-checked="yes"]'), null, { timeout: 300000, polling: 2000 });
        const pills = await page.locator('[data-app-updates] [data-app-update] .mat-item__end .mat-pill').allTextContents(); // (the block may be folded)
        expectTrue(pills.every(p => /^(Up to date|Built here|Could not check|Not looked for|Not checked yet|Failed|\d+ updates?)$/.test(p.trim())), 'each app says where it is: ' + pills.join(' | '));
        await shot(page, 'apps-checked-light');
      });

      await check('updates of the apps: the Update of one app posts and its job appears', async () => {
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        await idle(page);
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        await open(page, 'upd-apps');
        const named = process.env.MATOS_E2E_UPDATE_APP;
        const engines = ['matdock', 'matcad', 'matddns', 'matidentity', 'matsmtp'];
        const candidates = await page.locator('[data-app-updates] [data-app-update]').evaluateAll(rows => rows.map(r => ({ slug: r.getAttribute('data-app-update'), state: r.getAttribute('data-app-state') })));
        const pick = named ? candidates.find(c => c.slug === named) : candidates.find(c => c.state === 'uptodate' && !engines.some(e => c.slug.startsWith(e)));
        if (!pick) { console.log('      (no app that is up to date and no engine: set MATOS_E2E_UPDATE_APP to check the Update of one app)'); return; }
        const row = page.locator(`[data-app-update="${pick.slug}"]`);
        const name = (await row.locator('.mat-item__title').innerText()).trim();
        await row.locator('form[action*="handler=AppUpdate"] button').click();
        await page.locator('dialog[open] button[value="ok"]').waitFor({ timeout: 5000 });
        await Promise.all([page.waitForNavigation(), page.locator('dialog[open] button[value="ok"]').click()]);
        const said = (await page.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | ');
        expectTrue(said.includes(`Updating ${name}.`), 'it says so: ' + said);
        const jobs = await page.request.get(BASE + '/Jobs').then(r => r.text());
        expectTrue(jobs.includes(`Update ${name}`), 'the job of the app is there');
        const state = await page.locator(`[data-app-update="${pick.slug}"]`).getAttribute('data-app-state');
        console.log(`      ${name}: ${state} after the click`);
        await idle(page);
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        const after = await page.locator(`[data-app-update="${pick.slug}"]`).getAttribute('data-app-state');
        expectTrue(/^(uptodate|unsure|waiting)$/.test(after), `${name} ends without a failure: ${after}`);
      });
    }

    await check(`updates of the apps (${mode}): an update of several apps shows how far it is and ends`, async () => {
      await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
      await idle(page);
      const r = await page.request.post(BASE + '/api/updates/screen/simulate?kind=apps&delay=1500', { headers: { RequestVerificationToken: await token(page) } });
      expectEqual(r.status(), 200, 'the simulation starts (Development only)');
      await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
      await theme(page, mode);
      const progress = page.locator('[data-apps-progress]');
      await progress.waitFor({ timeout: 15000 });
      await page.waitForFunction(() => /of 3 done/.test(document.querySelector('[data-apps-progress]')?.textContent || ''), null, { timeout: 15000 });
      expectTrue(/Updating 3 apps: \d of 3 done/.test(await progress.innerText()), 'it says how far: ' + (await progress.innerText()).split('\n')[0]);
      expectTrue(/Now: .*simulated/i.test(await progress.innerText()), 'and the app now');
      expectTrue(await progress.locator('[role=progressbar]').getAttribute('aria-valuenow') !== null, 'the meter has a value');
      expectEqual(await page.locator('dialog[data-update-screen][open]').count(), 0, 'an update of apps does not lock the screen');
      await page.screenshot({ path: shots ? `${shots}/apps-progress-${mode}.png` : undefined });
      if (mode === 'light') {
        // while the page reads itself again, what the person chose stays: a selected app, an open Details (focus elsewhere, two rounds of the refresh)
        await open(page, 'upd-apps');
        const row = page.locator('[data-app-updates] [data-app-update]').first();
        await row.locator('input[data-select-row]').check();
        await row.locator('.mv-upd-app__more > summary').click();
        await page.evaluate(() => document.activeElement && document.activeElement.blur());
        await page.waitForTimeout(7000);
        expectTrue(await row.locator('input[data-select-row]').isChecked(), 'the selection survives the refresh');
        expectTrue(await row.locator('.mv-upd-app__more').evaluate(d => d.open), 'an open Details survives the refresh');
        expectTrue(await page.locator('[data-bulk-bar]').isVisible(), 'and the bar of Update selected');
        await row.locator('input[data-select-row]').uncheck();
      }
      await progress.waitFor({ state: 'detached', timeout: 30000 });
    });

    await check(`Update all (${mode}): the summary follows its parts, the apps, this computer, MatOS`, async () => {
      await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
      await idle(page);
      const r = await page.request.post(BASE + '/api/updates/screen/simulate?kind=all&delay=600', { headers: { RequestVerificationToken: await token(page) } });
      expectEqual(r.status(), 200, 'the simulation starts (Development only)');
      await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
      await theme(page, mode);
      expectEqual(await page.locator('[data-upd-headline]').innerText(), 'Updating everything', 'the headline says it');
      const seen = new Set();
      for (let i = 0; i < 60 && !seen.has('matos'); i++) {
        const text = await page.locator('[data-apps-progress]').innerText().catch(() => '');
        if (/Updating \d apps/.test(text)) { seen.add('apps'); }
        if (/Updating Simulated node/.test(text)) { seen.add('nodes'); }
        if (/Updating this computer/.test(text)) { seen.add('host'); if (mode === 'phone') { await shot(page, 'update-all-phone'); } }
        if (/Updating MatOS/.test(text)) { seen.add('matos'); }
        await page.waitForTimeout(700);
      }
      expectTrue(seen.has('nodes') && seen.has('host') && seen.has('matos'), 'the parts in turn (a node before this computer): ' + [...seen].join(', '));
      expectEqual(await page.locator('dialog[data-update-screen][open]').count(), 0, 'a simulation without a download locks nothing');
      await page.locator('[data-apps-progress]').waitFor({ state: 'detached', timeout: 30000 });
    });

    if (mode !== 'dark') {
      await check(`updates of the apps (${mode}): the page of an app shows its updates and keeps its own choice`, async () => {
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        const link = page.locator('[data-app-updates] a.mat-item__title[href^="/Apps/Details"]').first();
        const href = await link.getAttribute('href');
        await page.goto(BASE + href, { waitUntil: 'networkidle' });
        const section = page.locator('#app-updates');
        expectTrue(await section.isVisible(), 'the app page has its updates');
        expectTrue(await section.locator('form[action*="handler=CheckUpdates"] button').isVisible(), 'Check now');
        const select = section.locator('select[name="Policy"]');
        const before = await select.inputValue();
        await select.selectOption('notify');
        await Promise.all([page.waitForNavigation(), section.locator('form[action*="handler=UpdatePolicy"] button[type=submit]').click()]);
        expectEqual(await page.locator('#app-updates select[name="Policy"]').inputValue(), 'notify', 'the choice is kept');
        await page.locator('#app-updates').scrollIntoViewIfNeeded();
        await shot(page, `app-updates-${mode}`);
        await page.locator('#app-updates select[name="Policy"]').selectOption(before);
        await Promise.all([page.waitForNavigation(), page.locator('#app-updates form[action*="handler=UpdatePolicy"] button[type=submit]').click()]);
        expectEqual(await page.locator('#app-updates select[name="Policy"]').inputValue(), before, 'put back as it was');
      });

      await check(`Settings, Updates (${mode}): the automatic choice of an app in its details is kept`, async () => {
        await page.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
        await open(page, 'upd-apps');
        const row = page.locator('[data-app-updates] [data-app-update]').first();
        await row.locator('.mv-upd-app__more > summary').click();
        const select = row.locator('select[name="Policy"]');
        const before = await select.inputValue();
        const slug = await row.getAttribute('data-app-update');
        await select.selectOption('notify');
        await Promise.all([page.waitForNavigation(), row.locator('form[action*="handler=AppPolicy"] button[type=submit]').click()]);
        const again = page.locator(`[data-app-update="${slug}"] select[name="Policy"]`);
        expectEqual(await again.inputValue(), 'notify', 'the choice is kept');
        await open(page, 'upd-apps');
        await page.locator(`[data-app-update="${slug}"] .mv-upd-app__more > summary`).click();
        await again.selectOption(before);
        await Promise.all([page.waitForNavigation(), page.locator(`[data-app-update="${slug}"] form[action*="handler=AppPolicy"] button[type=submit]`).click()]);
        expectEqual(await page.locator(`[data-app-update="${slug}"] select[name="Policy"]`).inputValue(), before, 'put back as it was');
      });
    }
    if (mode === 'light') {
      await check('Settings, Updates in a window of the home screen', async () => {
        await page.goto(BASE + '/', { waitUntil: 'networkidle' });
        await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
        await page.goto(BASE + '/#/Settings/Updates', { waitUntil: 'networkidle' });
        if (!(await page.locator('.os-window').count())) {
          await page.evaluate(() => { const a = document.querySelector('a[data-window="/Settings/Updates"]'); if (a) { a.click(); } });
        }
        await page.waitForSelector('.os-window.is-active', { timeout: 5000 });
        const frame = page.frameLocator('.os-window.is-active .os-window__frame');
        await frame.locator('[data-upd-headline]').waitFor({ timeout: 30000 });
        expectTrue(await frame.locator('html.mv-in-window').count() === 1, 'the page knows it is in a window');
        await shot(page, 'updates-window');
      });
    }
    await ctx.close();
  }
}

// The update screen (docs/ARCHITECTURE.md "The update screen"): simulated updates (POST /api/updates/screen/simulate, Development only: a job with the title
// and the log lines of the real one that installs nothing) lock the home screen, a window on it and a second tab on a page of the toolkit; the steps, the
// bar and the words move; the end unlocks. Then a MatOS update that fails offers what happened, and one whose MatOS does not answer for a while (the endpoint
// cut off, as during a restart) says it waits and reloads into the new version at the end. Pictures go to MATOS_E2E_SHOTS when it names a folder.
async function updateScreen(signedIn, modes) {
  const shots = process.env.MATOS_E2E_SHOTS || '';
  const simulate = async (page, query) => {
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    const r = await page.request.post(BASE + '/api/updates/screen/simulate?' + query, { headers: { RequestVerificationToken: token } });
    expectEqual(r.status(), 200, 'the simulation starts (Development only)');
    return (await r.json()).job;
  };
  const screen = page => page.locator('dialog[data-update-screen][open]');
  const unlocked = page => page.waitForFunction(() => !document.querySelector('dialog[data-update-screen]').open, null, { timeout: 20000 });
  const theme = async (page, mode) => page.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
  const shot = async (page, name) => { if (shots) { await page.screenshot({ path: `${shots}/${name}.png` }); } };
  const waitIdle = async page => {
    // no update of an earlier check still runs
    for (let i = 0; i < 60; i++) {
      const v = await page.request.get(BASE + '/api/updates/screen').then(r => r.json());
      if (!v.active) { return; }
      await page.waitForTimeout(1000);
    }
    throw new Error('an update still runs');
  };

  for (const [mode, options] of modes) {
    const { ctx, page } = await signedIn(options);
    await check(`update screen (${mode}): an update of this computer locks the home screen, its windows and every tab, shows its steps and unlocks at the end`, async () => {
      await page.goto(BASE + '/', { waitUntil: 'networkidle' });
      await waitIdle(page);
      await theme(page, mode);
      // a window on the home screen (on a phone it fills the screen) and a second tab with a page of the toolkit outside it
      await page.evaluate(() => { const a = document.createElement('a'); a.setAttribute('data-window', '/Jobs'); a.setAttribute('data-title', 'Activity'); a.href = '/Jobs'; document.body.appendChild(a); a.click(); a.remove(); });
      const frame = page.frameLocator('.os-window iframe').first();
      await frame.locator('h1').first().waitFor({ state: 'attached', timeout: 15000 });
      const tab = await ctx.newPage();
      await tab.goto(BASE + '/Settings/Updates', { waitUntil: 'networkidle' });
      await theme(tab, mode);

      await simulate(page, 'kind=host&delay=1500');
      // the home screen looks at once, as a tab that is seen again does; the second tab waits for its next look (every 15 seconds)
      await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
      await screen(page).waitFor({ timeout: 20000 });
      await screen(tab).waitFor({ timeout: 20000 });
      expectEqual(await page.locator('dialog.os-update[open]').count(), 1, 'the home screen draws it in its own look');
      expectEqual(await tab.locator('dialog.mat-dialog.mv-update[open]').count(), 1, 'a page of the toolkit draws it with the toolkit');
      expectEqual(await frame.locator('dialog[data-update-screen][open]').count(), 0, 'a page in a window draws none of its own');
      expectTrue(/^Updating this computer/.test(await page.locator('[data-us-title]').innerText()), 'it says what is updated');
      expectEqual(await page.locator('[data-us-steps] li').count(), 5, 'the five steps of an update of this computer');

      // nothing underneath can be used, and Escape does not take it away
      await page.keyboard.press('Escape');
      expectEqual(await screen(page).count(), 1, 'Escape leaves it');
      const blocked = await page.locator('.os-status__brand').click({ timeout: 1500, trial: true }).then(() => false, () => true);
      expectTrue(blocked, 'the status bar underneath cannot be clicked');

      // the bar and the words move with the log
      const seen = new Set();
      const values = [];
      for (let i = 0; i < 50 && await screen(page).count(); i++) {
        seen.add(await page.locator('[data-us-step]').innerText());
        const now = await page.locator('[data-us-bar]').getAttribute('aria-valuenow');
        if (now !== null) { values.push(Number(now)); }
        if (i === 6) { await shot(page, `update-host-${mode}`); await shot(tab, `update-host-toolkit-${mode}`); }
        if (await page.locator('dialog[data-update-screen][data-state="ok"]').count()) { break; }
        await page.waitForTimeout(700);
      }
      expectTrue([...seen].some(s => /^(Downloading|Installing|Setting up) /.test(s)), 'the current step in plain words: ' + [...seen].join(' | '));
      expectTrue(values.length > 2 && values[values.length - 1] > values[0], 'the bar grows: ' + values.join(', '));
      expectTrue(values.every((v, i) => i === 0 || v >= values[i - 1]), 'and never goes back: ' + values.join(', '));

      // the end: said, then unlocked by itself
      await page.locator('dialog[data-update-screen][data-state="ok"]').waitFor({ timeout: 30000 });
      expectEqual(await page.locator('[data-us-title]').innerText(), 'This computer is up to date', 'the end is told');
      await unlocked(page);
      await unlocked(tab);
      expectTrue(await page.locator('.os-window').count() > 0, 'the window is still there');
      await tab.close();
    });

    if (mode === 'light') {
      await check('update screen: a MatOS update that fails says why, offers what happened (in a window) and unlocks', async () => {
        await page.goto(BASE + '/', { waitUntil: 'networkidle' });
        await waitIdle(page);
        const job = await simulate(page, 'kind=matos&fail=1&delay=1000');
        await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
        await screen(page).waitFor({ timeout: 20000 });
        expectTrue(/^Updating MatOS/.test(await page.locator('[data-us-title]').innerText()), 'MatOS is named');
        await page.locator('dialog[data-update-screen][data-state="error"]').waitFor({ timeout: 30000 });
        expectEqual(await page.locator('[data-us-title]').innerText(), 'MatOS could not be updated', 'the failure is told');
        expectTrue(/could not be downloaded/.test(await page.locator('[data-us-step]').innerText()), 'with its reason');
        await shot(page, 'update-failed-light');
        const link = page.locator('[data-us-link]');
        expectTrue(await link.isVisible(), 'what happened is offered');
        expectEqual(await link.getAttribute('data-window'), `/Jobs/Details?id=${job}`, 'the log of the job, in a window');
        await link.click();
        await unlocked(page);
        await page.frameLocator('.os-window iframe').last().locator('h1').first().waitFor({ state: 'attached', timeout: 15000 });

        // the end is told once: the next looks keep the screen free
        await page.waitForTimeout(3000);
        expectEqual(await screen(page).count(), 0, 'it stays unlocked');
      });

      await check('update screen: while MatOS does not answer (a restart) the screen waits, then the page loads into the new MatOS', async () => {
        await page.goto(BASE + '/', { waitUntil: 'networkidle' });
        await waitIdle(page);
        await simulate(page, 'kind=matos&delay=1500');
        await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
        await screen(page).waitFor({ timeout: 20000 });
        await page.evaluate(() => { window.__beforeReload = true; });
        // MatOS away, as during its restart: the requests fail on purpose, and the browser reports each one (not an error of a page)
        page.removeAllListeners('console');
        await page.route('**/api/updates/screen', route => route.abort());
        await page.locator('dialog[data-update-screen][data-state="away"]').waitFor({ timeout: 15000 });
        expectTrue(/MatOS is restarting/.test(await page.locator('[data-us-step]').innerText()), 'it says it waits for MatOS');
        await shot(page, 'update-away-light');
        await page.unroute('**/api/updates/screen');
        await page.locator('dialog[data-update-screen][data-state="ok"]').waitFor({ timeout: 40000 });
        await page.waitForFunction(() => !window.__beforeReload, null, { timeout: 15000 });
        await page.waitForLoadState('networkidle');
        expectEqual(await screen(page).count(), 0, 'the new page is free');
      });
    }
    await ctx.close();
  }
}

// A task that only waits (Development: /api/jobs/simulate, it stops when it is cancelled), and Cancel through the page's own form (the clean-up).
async function waitingTask(page, seconds, title) {
  if (!(await page.locator('input[name="__RequestVerificationToken"]').count())) { await page.goto(BASE + '/Jobs'); }
  const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const r = await page.request.post(BASE + `/api/jobs/simulate?seconds=${seconds}&title=${encodeURIComponent(title)}`, { headers: { RequestVerificationToken: token } });
  expectEqual(r.status(), 200, 'a task that waits is queued (Development only)');
  return (await r.json()).job;
}

async function jobState(page, id) {
  return (await page.request.get(BASE + `/api/jobs/${id}/log`, { headers: { Accept: 'application/json' } })).json();
}

async function jobUntil(page, id, until, what, ms = 30000) {
  const deadline = Date.now() + ms;
  for (;;) {
    const job = await jobState(page, id);
    if (until(job)) { return job; }
    if (Date.now() > deadline) { throw new Error(`${what}: the task is ${job.status} (${job.error || job.facts || ''})`); }
    await page.waitForTimeout(500);
  }
}

// The newest entry of the audit log (its id), and the entries of an action written after it: a check proves what this run wrote, not an earlier run.
async function auditNewest(page) {
  await page.goto(BASE + '/Settings/Logs?view=audit');
  const ids = await page.locator('[data-audit-entry]').evaluateAll(els => els.map(e => Number(e.getAttribute('data-audit-entry'))));
  return ids.length ? Math.max(...ids) : 0;
}

async function auditSince(page, since, action) {
  await page.goto(BASE + '/Settings/Logs?view=audit');
  return page.locator(`[data-action="${action}"]`).evaluateAll((els, s) => els.filter(e => Number(e.getAttribute('data-audit-entry')) > s).map(e => e.innerText), since);
}

async function cancelTask(page, id) {
  try {
    const job = await jobState(page, id);
    if (job.finished) { return; }
    await page.goto(BASE + '/Jobs');
    const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    await page.request.post(BASE + `/Jobs?handler=Cancel&id=${id}`, { form: { __RequestVerificationToken: token } });
  } catch (e) { /* the clean-up does its best */ }
}

// Cancel on Activity (docs/ARCHITECTURE.md "How a long task runs"): the queue never gets stuck, and a person sees it. MATOS_E2E_ONLY=jobs runs only this section.
async function jobsCancel(page) {
  let first = null;
  let second = null;
  let auditBefore = 0;
  try {
    await check('Activity: a task that runs says for how long, its last output and what waits behind it; Cancel drops the one that waits', async () => {
      auditBefore = await auditNewest(page);
      await page.goto(BASE + '/Jobs');
      first = await waitingTask(page, 300, 'e2e: a task that waits (first)');
      second = await waitingTask(page, 300, 'e2e: a task that waits (second)');
      // (behind whatever the dev stack runs right now)
      await jobUntil(page, first, j => j.status === 'Running', 'the first runs', 180000);
      await page.waitForTimeout(1500);
      await page.goto(BASE + '/Jobs');
      const now = page.locator(`[data-job-now="${first}"]`);
      await now.waitFor({ timeout: 10000 });
      const facts = await now.locator('[data-job-facts]').innerText();
      expectTrue(/^Running for \d+ (s|min)/.test(facts), 'how long it runs: ' + facts);
      expectTrue(/last output \d+ (s|min) ago/.test(facts), 'its last output: ' + facts);
      expectTrue(/\d+ waiting behind it/.test(facts), 'what waits behind it: ' + facts);
      const row = page.locator(`tr:has([data-job-cancel="${second}"])`);
      expectTrue(/^(Waiting for \d+ tasks? before it|Next in line)$/.test(await row.locator('[data-job-facts]').innerText()), 'where the second is in the line');
      await row.locator(`[data-job-cancel="${second}"]`).click();
      expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
      expectEqual((await jobState(page, second)).status, 'Queued', 'the task in question still waits while the question is open');
      await Promise.all([page.waitForURL(u => u.pathname === '/Jobs'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      const dropped = await jobUntil(page, second, j => j.finished, 'the second ends');
      expectEqual(dropped.status, 'Failed', 'it never ran');
      expectTrue(/^Cancelled by .+ before it started\.$/.test(dropped.error), 'cancelled by the person: ' + dropped.error);
      expectTrue(!/Waited 1 of/.test(dropped.text), 'its work never ran');
      // (the page after the redirect: the pill of the row says so once it is there)
      await page.locator(`tr:has(a[href="/Jobs/Details?id=${second}"]) .mat-pill`).filter({ hasText: 'Cancelled' }).waitFor({ timeout: 10000 });
    });
    await check('Activity: Cancel on the page of a task that runs stops it, and the page says so', async () => {
      expectTrue(first !== null, 'the first task');
      await page.goto(BASE + `/Jobs/Details?id=${first}`);
      await page.locator('[data-job-facts]').filter({ hasText: /Running for/ }).waitFor({ timeout: 10000 });
      await page.locator(`[data-job-cancel="${first}"]`).click();
      expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks');
      await Promise.all([page.waitForURL(u => u.pathname === '/Jobs/Details'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      const stopped = await jobUntil(page, first, j => j.finished, 'it ends', 20000);
      expectEqual(stopped.status, 'Failed', 'it ended');
      expectTrue(/^Cancelled by .+\.$/.test(stopped.error), 'cancelled by the person: ' + stopped.error);
      await page.locator('[data-job-status]').filter({ hasText: 'Cancelled' }).waitFor({ timeout: 10000 });
      expectTrue(await page.locator('[data-job-active]').isHidden(), 'no Cancel once it ended');
    });
    await check('Activity: Cancel is in the audit log', async () => {
      const entries = await auditSince(page, auditBefore, 'job.cancel');
      expectTrue(entries.some(t => t.includes('e2e: a task that waits (second)')), 'the waiting task cancelled in this run: ' + entries.join(' | '));
      expectTrue(entries.some(t => t.includes('e2e: a task that waits (first)')), 'the running task cancelled in this run: ' + entries.join(' | '));
    });
  } finally {
    for (const id of [first, second]) { if (id) { await cancelTask(page, id); } }
  }
}

// Restart this computer… (docs/ARCHITECTURE.md "Restart this computer"). Nothing restarts: the dev stack simulates it (Development), and every click on Restart is
// refused here without the mark of the simulation (data-simulated). MATOS_E2E_ONLY=restart runs only this section.
async function hostRestart(signedIn) {
  const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
  const screen = page.locator('dialog[data-update-screen][open]');
  let task = null;
  let auditBefore = 0;
  try {
    await check('Restart this computer…: Settings, Updates offers it in the block of this computer and names a task that runs before it restarts', async () => {
      auditBefore = await auditNewest(page);
      await page.goto(BASE + '/Settings/Updates');
      const block = page.locator('[data-host-updates]');
      if (!(await block.evaluate(d => d.open))) { await block.locator('summary').click(); }
      const button = block.locator('[data-host-restart]');
      expectEqual(await button.count(), 1, 'the button is there, not only when a restart is needed');
      expectEqual((await button.innerText()).trim(), 'Restart this computer…', 'its words');
      expectEqual(await button.getAttribute('data-simulated'), 'true', 'the dev stack only pretends (never click Restart otherwise)');
      expectTrue((await button.getAttribute('data-confirm') || '').includes('every app stop'), 'it says what stops');
      expectTrue((await button.getAttribute('data-confirm') || '').includes('loses what they have not saved'), 'and that unsaved work is lost');
      task = await waitingTask(page, 300, 'e2e: a task before the restart');
      await jobUntil(page, task, j => !j.finished, 'the task waits or runs');
      await button.click();
      expectEqual(await page.locator('dialog.mat-dialog[open]').count(), 1, 'a dialog asks first');
      await Promise.all([page.waitForURL(u => u.pathname === '/Settings/Updates'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      const ask = page.locator('[data-restart-ask]');
      await ask.waitFor({ timeout: 10000 });
      expectTrue((await ask.innerText()).includes('e2e: a task before the restart'), 'the task that runs is named');
      expectEqual(await ask.locator('[data-restart-anyway]').count(), 1, 'Restart anyway is offered');
      expectEqual(await screen.count(), 0, 'nothing restarted');
    });

    await check('Restart this computer…: the menu of MatOS asks, names the task, and the update screen locks the home screen until the computer is back', async () => {
      expectTrue(task !== null, 'the task of the check before');
      await page.goto(BASE + '/', { waitUntil: 'networkidle' });
      await page.locator('.os-status__brand').click();
      const item = page.locator('[data-os-restart-open]');
      await item.waitFor({ timeout: 5000 });
      expectEqual((await item.innerText()).trim(), 'Restart this computer…', 'the entry of the menu');
      await item.click();
      const box = page.locator('#os-restart[open]');
      await box.waitFor({ timeout: 5000 });
      expectEqual(await box.getAttribute('data-simulated'), 'true', 'the dev stack only pretends (never click Restart otherwise)');
      expectTrue((await box.locator('[data-os-restart-text]').innerText()).includes('every app stop'), 'the question says what stops');
      // Cancel leaves everything as it is
      await box.locator('[data-os-restart-cancel]').click();
      expectEqual(await page.locator('#os-restart[open]').count(), 0, 'Cancel closes it');
      await page.locator('.os-status__brand').click();
      await item.click();
      await box.waitFor({ timeout: 5000 });
      await box.locator('[data-os-restart-go]').click();
      await box.locator('[data-os-restart-title]').filter({ hasText: 'Restart anyway?' }).waitFor({ timeout: 10000 });
      expectTrue((await box.locator('[data-os-restart-jobs]').innerText()).includes('e2e: a task before the restart'), 'the task that runs is named');
      expectEqual((await box.locator('[data-os-restart-go]').innerText()).trim(), 'Restart anyway', 'the button says so');
      expectEqual(await box.getAttribute('data-simulated'), 'true', 'still only pretending');
      // Restart anyway; when the dev stack queued another task meanwhile it is named and asked about again (once or twice is fine).
      for (let round = 1; ; round++) {
        await box.locator('[data-os-restart-go]').click();
        const outcome = await Promise.race([
          screen.waitFor({ timeout: 20000 }).then(() => 'locked', () => 'nothing'),
          page.waitForFunction(() => {
            const b = document.querySelector('#os-restart');
            return b && b.open && b.querySelector('[data-os-restart-go]').getAttribute('aria-disabled') !== 'true';
          }, null, { timeout: 20000 }).then(() => 'asked', () => 'nothing'),
        ]);
        if (outcome === 'locked') { break; }
        expectTrue(outcome === 'asked', 'Restart anyway neither locked the screen nor asked again');
        expectTrue(round < 3, 'the restart is asked about again and again');
        expectEqual(await box.locator('[data-os-restart-title]').innerText(), 'Restart anyway?', 'asked again, naming what started since');
        console.log('      asked again: ' + (await box.locator('[data-os-restart-jobs]').innerText()).replace(/s+/g, ' '));
      }
      expectEqual(await page.locator('[data-us-title]').innerText(), 'Restarting this computer', 'the update screen says what happens');
      expectEqual(await page.locator('[data-us-steps] li').count(), 2, 'its two steps: Restart, Back');
      const blocked = await page.locator('.os-status__brand').click({ timeout: 1500, trial: true }).then(() => false, () => true);
      expectTrue(blocked, 'the home screen underneath cannot be used');
      await page.locator('[data-us-step]').filter({ hasText: 'Waiting for the computer to come back' }).waitFor({ timeout: 30000 });
      await page.locator('dialog[data-update-screen][data-state="ok"]').waitFor({ timeout: 40000 });
      expectEqual(await page.locator('[data-us-title]').innerText(), 'This computer was restarted', 'the end is told');
      await page.waitForFunction(() => !document.querySelector('dialog[data-update-screen]').open, null, { timeout: 20000 });
    });

    await check('Restart this computer…: the audit log has it', async () => {
      await page.goto(BASE + '/Settings/Logs?view=audit');
      const entries = await auditSince(page, auditBefore, 'host.restart');
      expectTrue(entries.some(t => t.includes('Restarted this computer') && t.includes('Done')), 'the restart of this run is in the audit log, done: ' + entries.join(' | '));
    });

    // Restart <node>… (a node of Settings, Nodes; none: nothing to check). Simulated as this computer's, it never locks the update screen: MatOS stays.
    await check('Restart <node>…: the block of a node offers it, names its apps, and a simulated restart never locks the screen', async () => {
      await page.goto(BASE + '/Settings/Updates');
      const blocks = await page.locator('[data-node-updates]').evaluateAll(els => els.map(e => ({ node: e.getAttribute('data-node-updates'), name: e.getAttribute('data-node-name'), restart: !!e.querySelector('[data-node-restart]') })));
      if (!blocks.length) { console.log('      (no node: add one under Settings, Nodes to check its block and its restart)'); return; }
      // the page of a node has the same block, open
      await page.goto(BASE + '/Settings/Node?id=' + blocks[0].node);
      expectEqual(await page.locator(`[data-node-updates="${blocks[0].node}"][open]`).count(), 1, 'the page of the node shows the updates of its system');
      const pick = blocks.find(b => b.restart);
      if (!pick) { console.log('      (no node MatOS can restart now, offline or not looked at: ' + blocks.map(b => b.name).join(', ') + ')'); return; }
      const before = await auditNewest(page);
      await page.goto(BASE + '/Settings/Updates');
      const block = page.locator(`[data-node-updates="${pick.node}"]`);
      if (!(await block.evaluate(d => d.open))) { await block.locator(':scope > summary').click(); }
      const button = block.locator('[data-node-restart]');
      expectEqual((await button.innerText()).trim(), `Restart ${pick.name}…`, 'its words name the node');
      expectEqual(await button.getAttribute('data-simulated'), 'true', 'the dev stack only pretends (never click Restart otherwise)');
      expectTrue((await button.getAttribute('data-confirm') || '').includes('MatOS goes on'), 'the question says MatOS goes on');
      expectTrue((await button.getAttribute('data-confirm') || '').includes('loses what they have not saved'), 'and that unsaved work is lost');
      await button.click();
      // the page is /Settings/Updates already: wait for the answer's navigation, not for the address
      await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      // a task that waits or runs (no app: it may reach the node) is named first; Restart anyway goes on
      for (let round = 0; round < 3 && await page.locator(`[data-node-restart-ask="${pick.node}"]`).count(); round++) {
        const anyway = page.locator(`[data-node-restart-ask="${pick.node}"] [data-restart-anyway]`);
        expectEqual(await anyway.getAttribute('data-simulated'), 'true', 'still only pretending');
        await anyway.click();
        // the page is /Settings/Updates already: wait for the answer's navigation, not for the address
      await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      }
      const said = (await page.locator('.mat-toast, .mat-alert').allInnerTexts()).join(' | ');
      expectTrue(said.includes(`${pick.name} restarts.`), 'it says so: ' + said);
      await page.locator(`[data-node-updates="${pick.node}"] [data-node-restarting]`).waitFor({ timeout: 10000 });
      expectEqual(await page.locator(`[data-node-updates="${pick.node}"] > summary [data-upd-state]`).getAttribute('data-upd-state'), 'updating', 'its block says it restarts');
      expectEqual(await page.locator('dialog[data-update-screen][open]').count(), 0, 'the update screen stays unlocked');
      expectEqual(await page.locator('[data-await-restart]').count(), 0, 'the page does not wait for MatOS');
      // the page reads itself again until the node is back (simulated: a few seconds pending, a few away)
      await page.locator(`[data-node-updates="${pick.node}"] [data-node-restarting]`).waitFor({ state: 'detached', timeout: 60000 });
      expectEqual(await page.locator('dialog[data-update-screen][open]').count(), 0, 'nothing locked meanwhile');
      const entries = await auditSince(page, before, 'node.restart');
      expectTrue(entries.some(t => t.includes('Restarted a node') && t.includes(pick.name)), 'the audit log names the node: ' + entries.join(' | '));
    });
  } finally {
    if (task) { await cancelTask(page, task); }
    await ctx.close();
  }
}

// The menu of MatOS behind the logo, the dock the person keeps, the folders of the person (docs/ARCHITECTURE.md "The home screen"). It puts the home screen
// back as it comes at the end (DELETE /api/home).
// A folder is a button: the colour of its name must come from the labels of the home screen, never from the button rules (light, dark, a dark wallpaper).
async function homeFolderColour(page) {
  await check('a folder is named in the colour of the apps, light, dark and on a dark wallpaper (a folder is a button, the toolkit must not give it its own)', async () => {
    await page.goto(BASE + '/');
    const before = await page.evaluate(() => [document.documentElement.getAttribute('data-theme'), document.body.classList.contains('os-desktop--dark-wall')]);
    try {
      for (const [theme, darkWall] of [['light', false], ['light', true], ['dark', false]]) {
        const [app, folder] = await page.evaluate(([t, d]) => {
          document.documentElement.setAttribute('data-theme', t);
          document.body.classList.toggle('os-desktop--dark-wall', d);
          const colour = sel => { const e = document.querySelector(sel); return e ? getComputedStyle(e).color : null; };
          return [colour('.os-grid > a.os-app'), colour('.os-grid > .os-folderbtn')];
        }, [theme, darkWall]);
        expectTrue(app && folder, `an app and a folder on the home screen (${theme}${darkWall ? ', dark wallpaper' : ''})`);
        expectEqual(folder, app, `the folder's name as the apps' (${theme}${darkWall ? ', dark wallpaper' : ''})`);
      }
    } finally {
      await page.evaluate(([t, d]) => { if (t) document.documentElement.setAttribute('data-theme', t); else document.documentElement.removeAttribute('data-theme'); document.body.classList.toggle('os-desktop--dark-wall', d); }, before);
    }
  });
}

async function homeMenuDockFolders(page, signedIn) {
  const token = () => page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const reset = async () => expectEqual((await page.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: await token() } })).status(), 204, 'the home screen as it comes');
  // (a check that fails before it awaits one must not leave a rejection behind)
  const saved = () => { const p = page.waitForResponse(r => r.url().endsWith('/api/home') && r.request().method() === 'PUT'); p.catch(() => {}); return p; };
  const menu = () => page.locator('.os-menu[role=menu]:not([id])');
  const entry = text => menu().locator('.os-menu__item', { hasText: text }).first();
  // what the dock shows (the app MatOS is in it too, seen on a phone only: its own check, homeInstalled)
  const dockKeys = () => page.locator('[data-os-dock] > [data-dock-key]').evaluateAll(els => els.filter(e => getComputedStyle(e).display !== 'none').map(e => e.getAttribute('data-dock-key')));
  const focused = () => page.evaluate(() => (document.activeElement && document.activeElement.textContent || '').trim());
  const center = async (selector, part) => {
    const b = await page.locator(selector).first().boundingBox();
    return part === 'left' ? { x: b.x + 6, y: b.y + b.height / 2 } : { x: b.x + b.width / 2, y: b.y + b.height / 2 };
  };
  // the mouse drags from one place to another, a step at a time; `to` is asked again at the end (the things make room meanwhile)
  const dragTo = async (from, to) => {
    const a = await from();
    await page.mouse.move(a.x, a.y);
    await page.mouse.down();
    await page.mouse.move(a.x + 12, a.y + 4, { steps: 3 });
    const b = await to();
    await page.mouse.move(b.x, b.y, { steps: 18 });
    const c = await to();
    await page.mouse.move(c.x, c.y, { steps: 4 });
    await page.waitForTimeout(150);
  };

  await check('the menu of MatOS behind the logo: about, the settings and their parts in windows, the updates, the windows, sign out; keys and Escape', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-status__brand img[src="/img/logo.svg"]').count(), 1, 'the logo stays the planet');
    await page.click('.os-status__brand');
    const brand = page.locator('#os-brand-menu');
    expectTrue(await brand.isVisible(), 'the menu opens under the logo');
    expectEqual(await page.getAttribute('.os-status__brand', 'aria-expanded'), 'true', 'aria-expanded');
    expectTrue(/About MatOS/.test(await focused()), 'the focus is on its first entry');
    const text = await brand.innerText();
    for (const what of ['About MatOS', 'Settings', 'Updates', 'Store', 'Activity', 'Task Manager', 'Edit the home screen', 'Sign out']) {
      expectTrue(text.includes(what), 'the menu has ' + what);
    }
    expectTrue(!(await brand.locator('[data-os-do="desktop"]').isVisible()), 'no Show the desktop without a window');
    await page.keyboard.press('ArrowDown');
    expectTrue(/^Settings/.test(await focused()), 'the arrow keys go down: Settings');
    await page.keyboard.press('ArrowRight');
    const sub = page.locator('#os-settings-menu');
    expectTrue(await sub.isVisible(), 'the right arrow opens the settings beside it');
    expectEqual(await focused(), 'General', 'and goes into them');
    for (const part of ['/Settings', '/Settings/Address', '/Settings/Engines', '/Settings/Nodes', '/Settings/Updates', '/Settings/System']) {
      expectEqual(await sub.locator(`[data-window="${part}"]`).count(), 1, part + ' in the settings');
    }
    await page.keyboard.press('ArrowLeft');
    expectTrue(!(await sub.isVisible()) && /^Settings/.test(await focused()), 'the left arrow goes back to Settings');
    await page.keyboard.press('Escape');
    expectTrue(!(await brand.isVisible()), 'Escape closes the menu');

    // the pointer on Settings opens its parts; one of them opens in a window
    await page.click('.os-status__brand');
    await page.hover('#os-brand-menu [data-os-sub="os-settings-menu"]');
    await sub.waitFor({ state: 'visible' });
    await sub.locator('[data-window="/Settings/Engines"]').click();
    await page.waitForFunction(() => location.hash === '#/Settings/Engines');
    expectTrue(!(await brand.isVisible()), 'the menu closed');
    await page.click('.os-status__brand');
    expectTrue(await brand.locator('[data-os-do="desktop"]').isVisible() && await brand.locator('[data-os-do="close-all"]').isVisible(), 'with a window: Show the desktop, Close all windows');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);

    // About MatOS: the version, and the way to the updates
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-about]');
    const about = page.locator('#os-about');
    expectTrue(await about.isVisible(), 'About MatOS opens');
    expectTrue(/Version \S+/.test(await about.innerText()), 'with the version');
    await page.keyboard.press('Escape');
    expectTrue(!(await about.isVisible()), 'Escape closes it');
  });

  await check('the home of the classic view: the figures, the apps and the parts of MatOS as plain links', async () => {
    await page.goto(BASE + '/Home', { waitUntil: 'networkidle' });
    expectTrue(await page.locator('.mat-nav').isVisible(), 'the menu of the toolkit on the left');
    expectEqual(await page.locator('.mv-glance').first().locator('.mv-glance__card').count(), 4, 'the figures');
    expectEqual(await page.locator('.mv-homeapp[data-window]').count(), 0, 'no windows here');
    // an app opens itself in a new tab, never in a frame beside this menu
    const app = page.locator('.mv-homeapp[href^="/Apps/Open"]').first();
    if (await app.count()) {
      const [tab] = await Promise.all([page.waitForEvent('popup'), app.click()]);
      await tab.waitForURL(u => new URL(u).origin !== new URL(BASE).origin, { waitUntil: 'commit' });
      await tab.close();
      expectEqual(new URL(page.url()).pathname, '/Home', 'the classic view stays');
    }
    await Promise.all([page.waitForURL(u => new URL(u).pathname === '/Backups'), page.locator('.mv-homeapp[href="/Backups"]').click()]);
  });
  await check('the classic view: Classic view in the menu of MatOS opens the page of the window in front with the menu on the left, the house goes back to the home screen and its windows', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await page.reload({ waitUntil: 'networkidle' });
    const classic = page.locator('#os-brand-menu [data-os-classic]');
    await page.click('.os-status__brand');
    expectTrue(await classic.isVisible(), 'Classic view in the menu of MatOS');
    expectEqual(await classic.getAttribute('href'), '/Home', 'without a window: the home of the classic view');
    await page.keyboard.press('Escape');

    // a window in front: its page, in this tab with the menu of the toolkit
    await page.click('.os-status__brand');
    await page.hover('#os-brand-menu [data-os-sub="os-settings-menu"]');
    await page.locator('#os-settings-menu [data-window="/Settings/Engines"]').click();
    await page.waitForFunction(() => {
      const f = document.querySelector('.os-window iframe');
      try { return !!f && f.contentWindow.location.pathname === '/Settings/Engines' && f.contentDocument.readyState === 'complete'; } catch (e) { return false; }
    });
    const inWindow = page.frameLocator('.os-window iframe').first();
    expectTrue(!(await inWindow.locator('[data-view-home]').isVisible()), 'in a window no house: the header bar is hidden there');
    await page.click('.os-status__brand');
    expectEqual(await classic.getAttribute('href'), '/Settings/Engines', 'the page of the window in front');
    await Promise.all([page.waitForURL(u => new URL(u).pathname === '/Settings/Engines'), classic.click()]);
    expectTrue(await page.locator('.mat-nav').isVisible(), 'the menu of the toolkit on the left');
    expectEqual((await page.locator('.mat-nav__item--sub.is-active').innerText()).trim(), 'Engines', 'on the same page');
    expectEqual((await page.locator('.mat-nav a.mat-nav__item[href="/"]').first().innerText()).trim(), 'Home screen', 'Home screen, the first entry of its menu');
    const house = page.locator('.mat-topbar [data-view-home]');
    expectTrue(await house.isVisible(), 'the house in the header bar');
    expectEqual(await house.getAttribute('aria-label'), 'Home screen', 'named Home screen');

    // back: the home screen with the window of before
    await Promise.all([page.waitForURL(u => new URL(u).pathname === '/'), house.click()]);
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 1 && location.hash === '#/Settings/Engines');
    expectEqual(await page.locator('.mat-nav').count(), 0, 'the home screen again, without the menu of the toolkit');
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
  });

  await check('the dock: an app kept there by its menu and by a drag, moved, dragged out, reset; the taskbar follows; the account keeps it', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await reset();
    await page.reload({ waitUntil: 'networkidle' });
    const asItComes = await dockKeys();
    expectEqual(asItComes, ['s:store', 's:apps', 's:backups', 's:settings'], 'the dock as it comes');

    await page.locator('.os-page [data-home-key="s:people"]').click({ button: 'right' });
    expectEqual(await entry('Keep in Dock').getAttribute('aria-checked'), 'false', 'Keep in Dock, not ticked');
    let put = saved();
    await entry('Keep in Dock').click();
    expectEqual((await put).status(), 204, 'kept: saved');
    expectEqual(await dockKeys(), asItComes.concat(['s:people']), 'People at the end of the dock');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await dockKeys(), asItComes.concat(['s:people']), 'the account keeps the dock');
    expectEqual(await page.locator('[data-os-pages][data-os-default]').count(), 1, 'the pages are still as they come');

    // Files dragged from the screen to the place before Apps: kept there, and still on the screen
    put = saved();
    await dragTo(() => center('.os-page [data-home-key="s:files"] .os-app__icon'), () => center('[data-os-dock] > [data-dock-key="s:apps"]', 'left'));
    expectEqual(await page.locator('.os-dock__slot').count(), 1, 'a gap opens in the dock');
    await page.mouse.up();
    await put;
    expectEqual(await dockKeys(), ['s:store', 's:files', 's:apps', 's:backups', 's:settings', 's:people'], 'Files kept before Apps');
    expectEqual(await page.locator('.os-page [data-home-key="s:files"]').count(), 1, 'and still on the screen');
    expectEqual(await page.locator('.os-window').count(), 0, 'the drag opened nothing');

    // People moved to the front of the dock, Files dragged up and away
    put = saved();
    await dragTo(() => center('[data-os-dock] > [data-dock-key="s:people"]'), () => center('[data-os-dock] > [data-dock-key="s:store"]', 'left'));
    await page.mouse.up();
    await put;
    expectEqual((await dockKeys())[0], 's:people', 'People first');
    put = saved();
    await dragTo(() => center('[data-os-dock] > [data-dock-key="s:files"]'), async () => { const b = await page.locator('.os-dock').boundingBox(); return { x: b.x + b.width / 2, y: b.y - 180 }; });
    await page.mouse.up();
    await put;
    expectEqual(await dockKeys(), ['s:people', 's:store', 's:apps', 's:backups', 's:settings'], 'Files left the dock');

    // the taskbar: a window of an app kept in the dock has its dot there; taken out of the dock, the window gets an icon of its own
    await page.click('[data-os-dock] > [data-dock-key="s:people"]');
    await page.waitForFunction(() => location.hash === '#/People');
    expectEqual(await page.locator('.os-dock__win').count(), 0, 'no icon of its own while People is kept');
    await page.locator('[data-os-dock] > [data-dock-key="s:people"]').click({ button: 'right' });
    put = saved();
    await entry('Remove from Dock').click();
    await put;
    expectEqual(await page.locator('.os-dock__win').count(), 1, 'out of the dock: the window has its icon there');
    await page.locator('.os-window.is-active .os-lights [data-win-min]').click();
    await page.waitForFunction(() => document.querySelector('.os-window').hidden);
    await page.locator('.os-page [data-home-key="s:people"]').click({ button: 'right' });
    expectEqual(await entry('Keep in Dock').getAttribute('aria-checked'), 'false', 'not ticked now');
    put = saved();
    await entry('Keep in Dock').click();
    await put;
    expectEqual(await page.locator('.os-dock__win').count(), 0, 'kept again: the icon of the window goes');
    expectEqual(await page.locator('[data-os-dock] > [data-dock-key="s:people"].is-running').count(), 1, 'and its dot is under People');
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);

    await page.locator('[data-os-dock] > [data-dock-key="s:store"]').click({ button: 'right' });
    put = saved();
    await entry('Reset the Dock').click();
    const body = (await put).request().postDataJSON();
    expectEqual(body.dock, null, 'reset: the dock as it comes is saved as none');
    expectEqual(await dockKeys(), asItComes, 'the dock as it comes');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-dock[data-dock-custom]').count(), 0, 'after a reload too');
  });

  await check('folders: an app dropped on another makes one, named at once; apps dragged in and out; renamed; an empty one deleted; the account keeps them', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: await token() }, data: { pages: [['s:jobs', 's:tasks', 's:files', 's:people']] } })).status(), 204, 'four apps first');
    await page.reload({ waitUntil: 'networkidle' });
    const panel = () => page.locator('.os-folder[data-folder-key]:not([hidden])');
    const inFolder = () => panel().locator('[data-folder-grid] > [data-home-key]').evaluateAll(els => els.map(e => e.getAttribute('data-home-key')));

    // Task Manager dropped on Activity
    await dragTo(() => center('.os-page [data-home-key="s:tasks"] .os-app__icon'), () => center('.os-page [data-home-key="s:jobs"] .os-app__icon'));
    expectEqual(await page.locator('.os-page [data-home-key="s:jobs"].is-drop-target').count(), 1, 'Activity shows it takes the app');
    let put = saved();
    await page.mouse.up();
    await put;
    await panel().waitFor({ state: 'visible' });
    expectEqual(await inFolder(), ['s:jobs', 's:tasks'], 'the two are in the new folder');
    expectEqual(await page.evaluate(() => document.activeElement && document.activeElement.className), 'os-folder__name', 'its name is asked at once');
    put = saved();
    await page.keyboard.type('Machine');
    await page.keyboard.press('Enter');
    await put;
    await page.keyboard.press('Escape');
    const tile = page.locator('.os-page .os-folderbtn[data-home-key^="f:"]:not([data-home-key="f:system"])');
    expectEqual(await tile.locator('[data-folder-label]').innerText(), 'Machine', 'the tile has the name');
    expectEqual(await tile.locator('.os-folderbtn__icon > *').count(), 2, 'and the small icons of the two');
    expectEqual(await page.locator('.os-page [data-home-key="s:jobs"], .os-page [data-home-key="s:tasks"]').count(), 0, 'they left the page');

    // Files dropped on the folder goes in; dragged out of the open folder it is on the page again
    put = saved();
    await dragTo(() => center('.os-page [data-home-key="s:files"] .os-app__icon'), () => center('.os-page .os-folderbtn[data-home-key^="f:"]:not([data-home-key="f:system"]) .os-app__icon'));
    await page.mouse.up();
    await put;
    await tile.click();
    expectEqual(await inFolder(), ['s:jobs', 's:tasks', 's:files'], 'Files went in');
    put = saved();
    await dragTo(() => center('.os-folder:not([hidden]) [data-home-key="s:files"] .os-app__icon'), async () => ({ x: 120, y: 820 }));
    expectEqual(await panel().count(), 0, 'out of the panel the folder closes');
    await page.mouse.up();
    await put;
    expectEqual(await page.locator('.os-page [data-home-key="s:files"]').count(), 1, 'Files is on the page again');

    // renamed by a click on its name; kept after a reload
    await tile.click();
    await panel().locator('[data-folder-title]').click();
    put = saved();
    await page.locator('.os-folder__name').fill('Tools');
    await page.keyboard.press('Enter');
    await put;
    await page.keyboard.press('Escape');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await tile.locator('[data-folder-label]').innerText(), 'Tools', 'the account keeps the name');
    await tile.click();
    expectEqual(await inFolder(), ['s:jobs', 's:tasks'], 'and what is in it');
    expectTrue(await page.locator('[data-folder-title]:visible').innerText() === 'Tools', 'the panel has the name');

    // its apps out of it by the menu, then the empty folder deleted
    for (const key of ['s:jobs', 's:tasks']) {
      if (!(await panel().count())) { await tile.click(); }
      await panel().locator(`[data-home-key="${key}"]`).click({ button: 'right' });
      put = saved();
      await entry('Out of the folder').click();
      await put;
    }
    expectEqual(await page.locator('.os-page [data-home-key="s:jobs"], .os-page [data-home-key="s:tasks"]').count(), 2, 'both on the page again');
    if (await panel().count()) { await page.keyboard.press('Escape'); }
    await tile.click();
    expectTrue(await panel().locator('.os-folder__empty').isVisible(), 'the empty folder says so');
    await page.keyboard.press('Escape');
    await tile.click({ button: 'right' });
    put = saved();
    await entry('Delete the folder').click();
    const after = (await put).request().postDataJSON();
    expectEqual(after.folders, [], 'no folder is saved');
    expectEqual(await page.locator('.os-folderbtn[data-home-key^="f:"]:not([data-home-key="f:system"]), .os-folder[data-folder-key]').count(), 0, 'the folder is gone');

    // a folder from the menu of an app, then the home screen as it comes again
    await page.locator('.os-page [data-home-key="s:people"]').click({ button: 'right' });
    put = saved();
    await entry('Into a new folder').click();
    await put;
    await panel().waitFor({ state: 'visible' });
    expectEqual(await inFolder(), ['s:people'], 'People in a new folder');
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');
    await reset();
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-folderbtn[data-home-key^="f:"]:not([data-home-key="f:system"])').count(), 0, 'reset: no folder of the person');
  });

  await check('a widget of a stopped app keeps its place and size and says so, also through a save; it wakes up when the app runs again', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await reset();
    await page.reload({ waitUntil: 'networkidle' });
    const key = await page.evaluate(() => { const w = document.querySelector('[data-home-key^="w:"][data-home-key*="/"]'); return w ? w.getAttribute('data-home-key') : null; });
    if (!key) { console.log('      no app with a widget is installed: nothing to stop'); return; }
    const slug = key.slice(2, key.indexOf('/'));
    const details = await page.evaluate(s => { const a = document.querySelector(`[data-home-key^="a:${s}"][data-details]`); return a ? a.getAttribute('data-details') : null; }, slug);
    expectTrue(!!details, 'the page of ' + slug);
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: await token() }, data: { pages: [['w:today', key]], sizes: { [key]: 'wide' } } })).status(), 204, 'the widget second, wide');
    const lifecycle = async (button, until) => {
      await page.goto(BASE + details);
      await page.locator(`form[action*="handler=${button}"] button`).click();
      for (let i = 0; i < 60; i++) {
        await page.goto(BASE + details);
        if (await page.locator(`form[action*="handler=${until}"] button:not([disabled])`).count()) { return; }
        await page.waitForTimeout(2000);
      }
      throw new Error(slug + ': ' + button + ' did not end');
    };
    await lifecycle('Stop', 'Start');
    try {
      await page.goto(BASE + '/', { waitUntil: 'networkidle' });
      const widget = page.locator(`.os-page [data-home-key="${key}"]`);
      expectEqual(await widget.count(), 1, 'the widget is still on the screen');
      expectEqual(await widget.getAttribute('data-asleep'), '', 'asleep');
      expectEqual(await widget.getAttribute('data-size'), 'wide', 'in its size');
      expectEqual(await page.locator('.os-page').first().locator(':scope > [data-home-key]').nth(1).getAttribute('data-home-key'), key, 'at its place');
      expectTrue(/Stopped|Not running|Exited/i.test(await widget.innerText()), 'it says the app is stopped: ' + (await widget.innerText()).replace(/\s+/g, ' '));
      // a change of the home screen meanwhile keeps it
      await page.locator('[data-home-key="w:today"]').click({ button: 'right', position: { x: 30, y: 30 } });
      const put = saved();
      await entry('Wide').click();
      expectTrue(((await put).request().postDataJSON().pages[0] || []).includes(key), 'a save keeps its place');
    } finally {
      await lifecycle('Start', 'Stop');
    }
    // the app answers again (it is asked anew after a minute at most): its values come back in the same place
    let awake = false;
    for (let i = 0; i < 30 && !awake; i++) {
      await page.goto(BASE + '/', { waitUntil: 'networkidle' });
      awake = await page.locator(`.os-page [data-home-key="${key}"]:not([data-asleep])`).count() === 1;
      if (!awake) { await page.waitForTimeout(5000); }
    }
    expectTrue(awake, 'awake again');
    await reset();
  });
  await check('the widget gallery: from the menu of the screen, the bar while editing and the menu of MatOS; MatOS first, then each app; previews and sizes', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await reset();
    await page.reload({ waitUntil: 'networkidle' });
    const gallery = page.locator('#os-gallery');
    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Add a widget').click();
    expectTrue(await gallery.isVisible(), 'the menu of the screen opens it');
    expectEqual(await gallery.locator('.os-gallery__group-title').first().innerText(), 'MatOS', 'MatOS first');
    const items = await gallery.locator('.os-gallery__item:not([hidden])').count();
    expectEqual(items, await page.locator('.os-page [data-widget]').count(), 'every widget of the screen is in it');
    expectEqual(await gallery.locator('.os-gallery__item.is-on').count(), items, 'all of them on the home screen as it comes');
    expectEqual(await gallery.locator('.os-gallery__item:not([hidden]) [data-gallery-preview] > .os-widget').count(), items, 'each with a preview');
    const apps = await page.evaluate(() => [...new Set([...document.querySelectorAll('.os-page [data-home-key^="w:"][data-home-key*="/"]')].map(w => w.getAttribute('data-home-key').split('/')[0]))].length);
    expectEqual(await gallery.locator('.os-gallery__group').count(), 1 + apps, 'a group for each app with widgets');
    await page.keyboard.press('Escape');
    expectTrue(!(await gallery.isVisible()), 'Escape closes it');
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="widgets"]');
    expectTrue(await gallery.isVisible(), 'the menu of MatOS opens it');
    await gallery.locator('[data-os-gallery-close]').click();
    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Edit the home screen').click();
    await page.click('.os-editbar [data-os-gallery-open]');
    expectTrue(await gallery.isVisible(), 'the bar while editing opens it');
    await page.keyboard.press('Escape');
    await page.locator('[data-os-done]').click();
  });

  await check('a widget removed waits in the gallery and comes back in the size chosen, by Add or by a drag onto the page', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await reset();
    await page.reload({ waitUntil: 'networkidle' });
    const gallery = page.locator('#os-gallery');
    // by its minus while editing
    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Edit the home screen').click();
    let put = saved();
    await page.locator('.os-page [data-home-key="w:backups"] > .os-remove').click({ force: true }); // it wiggles
    expectTrue((await put).request().postDataJSON().hidden.includes('w:backups'), 'removed');
    await page.locator('[data-os-done]').click();
    await page.mouse.click(1300, 800, { button: 'right' });
    expectTrue(!(await menu().innerText()).includes('Backups'), 'Show again lists no widget (they wait in the gallery)');
    await entry('Add a widget').click();
    const backups = gallery.locator('[data-gallery-key="w:backups"]');
    expectTrue(!(await backups.getAttribute('class')).includes('is-on'), 'Backups waits in the gallery');
    await backups.locator('[data-gallery-size="medium"]').click();
    expectEqual(await backups.locator('[data-gallery-preview]').getAttribute('data-size'), 'medium', 'the preview in the size chosen');
    put = saved();
    await backups.locator('[data-gallery-add]').click();
    const body = (await put).request().postDataJSON();
    expectTrue(!body.hidden.includes('w:backups') && body.sizes['w:backups'] === 'medium', 'added, medium');
    expectTrue(!(await gallery.isVisible()), 'the gallery closed');
    expectEqual(await page.getAttribute('.os-page [data-home-key="w:backups"]', 'data-size'), 'medium', 'on the page, medium');

    // by its menu, then back by a drag of its preview onto the page
    await page.locator('.os-page [data-home-key="w:activity"]').click({ button: 'right', position: { x: 20, y: 20 } });
    put = saved();
    await entry('Remove widget').click();
    await put;
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="widgets"]');
    put = saved();
    await dragTo(() => center('[data-gallery-key="w:activity"] [data-gallery-preview]'), () => center('.os-page [data-home-key="w:apps"]', 'left'));
    expectTrue(!(await gallery.isVisible()), 'a drag out of the gallery closes it');
    await page.mouse.up();
    expectTrue(!(await put).request().postDataJSON().hidden.includes('w:activity'), 'dragged onto the page');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-page [data-home-key="w:activity"], .os-page [data-home-key="w:backups"]').count(), 2, 'both kept after a reload');
    await reset();
  });

  await check('a widget in place: its size by the handle (a drag, a click) and by its menu; moved to another page over a dot', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: await token() }, data: { pages: [['w:today', 'w:apps', 's:jobs'], ['s:people']] } })).status(), 204, 'two pages');
    await page.reload({ waitUntil: 'networkidle' });
    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('Edit the home screen').click();
    const apps = page.locator('.os-page [data-home-key="w:apps"]');
    expectEqual(await apps.locator('> .os-resize').count(), 1, 'a size handle while editing');
    let put = saved();
    await dragTo(() => center('.os-page [data-home-key="w:apps"] > .os-resize'), async () => { const b = await apps.boundingBox(); return { x: b.x + b.width + 40, y: b.y + b.height * 2 + 30 }; });
    await page.mouse.up();
    expectEqual((await put).request().postDataJSON().sizes['w:apps'], 'medium', 'dragged larger: medium');
    put = saved();
    await apps.locator('> .os-resize').click({ force: true }); // it wiggles
    await put;
    expectEqual(await apps.getAttribute('data-size'), 'small', 'a click: the next size');
    // (Done saves too: waited for, so that the saves below are their own)
    put = saved();
    await page.locator('[data-os-done]').click();
    await put;
    await apps.click({ button: 'right', position: { x: 20, y: 20 } });
    put = saved();
    await entry('Medium').click();
    await put;
    expectEqual(await apps.getAttribute('data-size'), 'medium', 'its menu: medium');

    // dragged over the dot of the second page of the person (the last screen: the first page may continue on a screen of its own), it moves there
    put = saved();
    await dragTo(() => center('.os-page [data-home-key="w:apps"]', 'left'), () => center('.os-dots .os-dot:last-child'));
    await page.waitForTimeout(700);
    await page.mouse.up();
    const after = (await put).request().postDataJSON();
    expectTrue(after.pages.length === 2 && after.pages[1].includes('w:apps'), 'on the second page: ' + JSON.stringify(after.pages));
    await reset();
  });

  await check('the menu of MatOS, a folder and the dock in light, dark and on a phone', async () => {
    for (const [mode, options] of [['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }], ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }], ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }]]) {
      const { ctx, page: p } = await signedIn(options);
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      const t = await p.locator('input[name="__RequestVerificationToken"]').first().inputValue();
      await p.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: t }, data: { pages: [['f:e2e', 's:jobs']], dock: ['s:apps', 's:people'], folders: [{ key: 'f:e2e', name: 'E2E', items: ['s:tasks', 's:files'] }] } });
      await p.reload({ waitUntil: 'networkidle' });
      if (mode === 'dark') { await p.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark')); }
      // (a phone: the app MatOS first, put there because the dock of the person lacks it)
      const phone = mode === 'phone';
      expectEqual(await p.locator('[data-os-dock] > [data-dock-key]').evaluateAll(l => l.map(e => e.getAttribute('data-dock-key'))), ['s:matos', 's:apps', 's:people'], mode + ': the dock of the person, MatOS first');
      expectEqual(await p.locator('[data-os-dock] > [data-dock-key]:visible').count(), phone ? 3 : 2, mode + ': MatOS seen only on a phone');
      expectEqual(await p.locator('.os-page .os-folderbtn[data-home-key="f:e2e"] .os-folderbtn__icon > *').count(), 2, mode + ': the folder with its icons');
      await p.locator('.os-page .os-folderbtn[data-home-key="f:e2e"]').click();
      expectTrue(await p.locator('#os-folder-u-e2e').isVisible(), mode + ': the folder opens');
      const wide = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 0, mode + ': nothing sideways');
      await p.keyboard.press('Escape');
      const inside = async loc => { const b = await loc.boundingBox(); const v = p.viewportSize(); return b.x >= 0 && b.y >= 0 && b.x + b.width <= v.width && b.y + b.height <= v.height; };
      // the menu of MatOS: behind the logo of the status bar, on a phone in the panel MatOS (no status bar there)
      const panel = p.locator('#os-center');
      const menuOfMatOS = async () => {
        if (!phone) { await p.click('.os-status__brand'); return; }
        await p.locator('[data-os-dock] > [data-dock-key="s:matos"]').click();
        await panel.waitFor({ state: 'visible' });
        // the sheet has come up (an animation with fill both stays listed: its state says it ended)
        await p.waitForFunction(() => document.querySelector('[data-os-center-sheet]').getAnimations().every(a => a.playState === 'finished'));
      };
      const entry = sel => phone ? panel.locator('.os-center__list ' + sel).first() : p.locator('#os-brand-menu ' + sel);
      await menuOfMatOS();
      const brandMenu = phone ? panel.locator('[data-os-center-sheet]') : p.locator('#os-brand-menu');
      expectTrue(await brandMenu.isVisible(), mode + ': the menu of MatOS');
      expectTrue(await inside(brandMenu), mode + ': the menu is on the screen');
      expectEqual(await entry('[data-os-classic]').getAttribute('href'), '/Home', mode + ': Classic view, without a window to its home');
      if (phone) {
        expectTrue(await panel.locator('.os-menu__label', { hasText: 'Settings' }).isVisible(), mode + ': the settings in the panel');
        await panel.locator('.os-center__list [data-window="/Settings/Engines"]').click();
      } else {
        await p.click('#os-brand-menu [data-os-sub="os-settings-menu"]');
        expectTrue(await p.locator('#os-settings-menu').isVisible() && await inside(p.locator('#os-settings-menu')), mode + ': the settings open on the screen');
        await p.click('#os-settings-menu [data-window="/Settings/Engines"]');
      }
      await p.waitForFunction(() => location.hash === '#/Settings/Engines');
      expectTrue(!(await brandMenu.isVisible()), mode + ': a part of the settings in a window, the menu closed');
      if (phone) { await p.locator('.os-window.is-active .os-homebar').click(); await p.waitForFunction(() => !document.querySelector('.os-window.is-active')); }
      await menuOfMatOS();
      await entry('[data-os-do="close-all"]').click();
      await p.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
      // the widget gallery fits the screen
      await menuOfMatOS();
      await entry('[data-os-do="widgets"]').click();
      expectTrue(await p.locator('#os-gallery').isVisible() && await inside(p.locator('#os-gallery .os-gallery__panel')), mode + ': the widget gallery on the screen');
      expectTrue(await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth) <= 0, mode + ': the gallery, nothing sideways');
      await p.keyboard.press('Escape');
      await p.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: t } });
      await ctx.close();
    }
  });

  // ---- All apps: the drawer
  const drawer = page.locator('#os-drawer');
  const inDrawer = () => drawer.locator('.os-drawer__grid > [data-home-key]:visible').evaluateAll(els => els.map(e => e.getAttribute('data-home-key')));
  // (it slides up: what is measured waits until it is there)
  const settled = p => p.waitForFunction(() => document.querySelector('.os-drawer__sheet').getAnimations().every(a => a.playState === 'finished'));
  const openDrawer = async () => { await page.click('.os-dock__all'); await drawer.waitFor({ state: 'visible' }); await settled(page); };
  const closed = () => drawer.waitFor({ state: 'hidden' });
  const activeKey = () => page.evaluate(() => document.activeElement && document.activeElement.getAttribute('data-home-key'));

  await check('All apps: the button in the dock opens it; every app A to Z wherever it is (a page, a folder, off the screen, the engines); its search and keys; Escape, a click beside the apps and Back close it', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: await token() }, data: { pages: [['w:today', 'f:e2e', 's:jobs']], hidden: ['s:people'], folders: [{ key: 'f:e2e', name: 'E2E', items: ['s:tasks'] }] } })).status(), 204, 'People off the screen, Task Manager in a folder');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-dock__all').count(), 1, 'the button in the dock');
    await openDrawer();
    expectEqual(await page.getAttribute('.os-dock__all', 'aria-expanded'), 'true', 'aria-expanded');
    expectEqual(await page.evaluate(() => document.activeElement && document.activeElement.hasAttribute('data-os-drawer-find')), true, 'the focus is in its search');
    const keys = await inDrawer();
    expectEqual(new Set(keys).size, keys.length, 'every app once');
    for (const key of ['s:jobs', 's:tasks', 's:people', 's:store', 's:settings', 's:files']) { expectTrue(keys.includes(key), key + ' is in it'); }
    const engines = await page.locator('#os-folder-system .os-app[data-about^="/Engines?id="]').count();
    expectEqual(await drawer.locator('.os-drawer__grid > .os-app[data-about^="/Engines?id="]').count(), engines, 'the engines of System');
    const all = await page.evaluate(() => [...document.querySelectorAll('.os-page > [data-home-key], [data-folder-grid] > [data-home-key], [data-os-hidden] > [data-home-key], [data-os-spare] > [data-home-key]')]
      .filter(e => /^[as]:/.test(e.getAttribute('data-home-key')) && e.matches('.os-app[data-window]')).length);
    expectEqual(keys.length, all, 'as many as the home screen has apps');
    const titles = await drawer.locator('.os-drawer__grid > [data-home-key]').evaluateAll(els => els.map(e => e.getAttribute('data-title') || ''));
    expectEqual(titles, [...titles].sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' })), 'A to Z');
    expectEqual(await page.locator('#os-drawer [style], .os-drawer__grid .os-remove').count(), 0, 'no inline style, no minus');

    // the search, then Escape clears it first
    await page.keyboard.type('peop');
    expectEqual(await inDrawer(), ['s:people'], 'the search: only People');
    await page.keyboard.type('xyz');
    expectTrue(await drawer.locator('[data-os-drawer-none]').isVisible(), 'no app: it says so');
    await page.keyboard.press('Escape');
    expectTrue(await drawer.isVisible() && (await inDrawer()).length === keys.length, 'Escape clears the search first');

    // the keys: down into the grid, along a row and a row down; Tab stays in the drawer
    await page.keyboard.press('ArrowDown');
    expectEqual(await activeKey(), keys[0], 'down: the first app');
    await page.keyboard.press('ArrowRight');
    expectEqual(await activeKey(), keys[1], 'right: the second');
    const cols = await page.evaluate(() => getComputedStyle(document.querySelector('[data-os-drawer-grid]')).gridTemplateColumns.split(' ').length);
    await page.keyboard.press('ArrowDown');
    expectEqual(await activeKey(), keys[Math.min(1 + cols, keys.length - 1)], 'down: a row further');
    expectEqual(await drawer.locator('.os-drawer__grid > [tabindex="0"]').count(), 1, 'one app takes the Tab');
    for (let i = 0; i < 7; i++) {
      await page.keyboard.press(i % 3 === 2 ? 'Shift+Tab' : 'Tab');
      expectTrue(await page.evaluate(() => !!document.activeElement.closest('#os-drawer')), 'Tab stays in the drawer (' + i + ')');
    }
    await page.keyboard.press('Escape');
    await closed();
    expectEqual(await page.evaluate(() => document.activeElement && document.activeElement.classList.contains('os-dock__all')), true, 'the focus is back on the button');
    await page.waitForFunction(() => !(history.state && history.state.osDrawer));

    // a click beside the apps (the veil above the sheet), and Back
    await openDrawer();
    const sheet = await drawer.locator('.os-drawer__sheet').boundingBox();
    await page.mouse.click(sheet.x + sheet.width / 2, sheet.y - 5);
    await closed();
    await openDrawer();
    await page.goBack();
    await closed();
    expectEqual(await page.evaluate(() => location.pathname + location.hash), '/', 'Back closed it and the address is the home screen');

    // the menus of MatOS and of the screen open it too; an app opens by a click, in a window, and the drawer goes
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="apps"]');
    await drawer.waitFor({ state: 'visible' });
    await page.keyboard.press('Escape');
    await closed();
    await page.mouse.click(1300, 800, { button: 'right' });
    await entry('All apps').click();
    await drawer.waitFor({ state: 'visible' });
    await drawer.locator('.os-drawer__grid > [data-home-key="s:people"]').click();
    await page.waitForFunction(() => location.hash === '#/People');
    expectTrue(!(await drawer.isVisible()), 'opening an app closed the drawer');
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
    await reset();
  });

  await check('All apps: an app dragged out onto the desktop and into the dock, its menu adds one to the home screen and keeps one in the dock; the account keeps it', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await reset();
    expectEqual((await page.request.put(BASE + '/api/home', { headers: { RequestVerificationToken: await token() }, data: { hidden: ['s:people'] } })).status(), 204, 'People off the screen');
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-page [data-home-key="s:store"], .os-page [data-home-key="s:people"]').count(), 0, 'Store (only in the dock as it comes) and People are on no page');

    // People out of the drawer onto the desktop, where the widget Apps is: it takes that cell (free positioning) and Apps moves aside
    const appsWas = await page.locator('.os-page [data-home-key="w:apps"]').boundingBox();
    await openDrawer();
    let put = saved();
    await dragTo(() => center('#os-drawer [data-home-key="s:people"] .os-app__icon'), async () => ({ x: appsWas.x + 6, y: appsWas.y + appsWas.height / 2 }));
    expectTrue(!(await drawer.isVisible()), 'the drawer goes when an app is dragged out');
    await page.mouse.up();
    let body = (await put).request().postDataJSON();
    expectTrue(!body.hidden.includes('s:people') && body.pages.flat().includes('s:people'), 'People is on the page: ' + JSON.stringify(body.pages));
    const peopleNow = await page.locator('.os-pages > .os-page:first-child > [data-home-key="s:people"]').boundingBox();
    expectTrue(peopleNow && Math.abs(peopleNow.x - appsWas.x) < 2 * appsWas.width && Math.abs(peopleNow.y - appsWas.y) < appsWas.height + 40, 'on the first page, near where it was let go');
    expectEqual(await page.evaluate(() => {
      const boxes = [...document.querySelectorAll('.os-pages > .os-page:first-child > [data-home-key]')].map(t => t.getBoundingClientRect());
      return boxes.filter((a, i) => boxes.some((b, j) => j > i && a.left < b.right - 1 && b.left < a.right - 1 && a.top < b.bottom - 1 && b.top < a.bottom - 1)).length;
    }), 0, 'what was there moved aside: nothing on top of another');
    expectEqual(await page.locator('.os-window').count(), 0, 'the drag opened nothing');

    // Backups out of the dock, then dragged out of the drawer into the dock: kept there, and (never on the home screen) still only in the drawer
    await page.locator('[data-os-dock] > [data-dock-key="s:backups"]').click({ button: 'right' });
    put = saved();
    await entry('Remove from Dock').click();
    await put;
    await openDrawer();
    put = saved();
    await dragTo(() => center('#os-drawer [data-home-key="s:backups"] .os-app__icon'), () => center('[data-os-dock] > [data-dock-key="s:apps"]', 'left'));
    expectEqual(await page.locator('.os-dock__slot').count(), 1, 'a gap opens in the dock');
    await page.mouse.up();
    body = (await put).request().postDataJSON();
    expectEqual(await dockKeys(), ['s:store', 's:backups', 's:apps', 's:settings'], 'Backups kept before Apps');
    expectTrue(!body.pages.flat().includes('s:backups') && !body.hidden.includes('s:backups'), 'and not on the home screen');
    expectEqual(await page.locator('[data-os-spare] > [data-home-key="s:backups"]').count(), 1, 'it waits for the drawer as before');

    // Store by its menu: Add to home screen
    await openDrawer();
    await drawer.locator('[data-home-key="s:store"]').click({ button: 'right' });
    const text = await menu().innerText();
    for (const what of ['Add to home screen', 'Keep in Dock', 'Open', 'Open in a new tab']) { expectTrue(text.includes(what), 'its menu has ' + what); }
    expectEqual(await entry('Keep in Dock').getAttribute('aria-checked'), 'true', 'Store is kept in the dock');
    put = saved();
    await entry('Add to home screen').click();
    body = (await put).request().postDataJSON();
    expectTrue(body.pages.flat().includes('s:store'), 'Store on the home screen');
    expectTrue(!(await drawer.isVisible()), 'the drawer closed');
    expectEqual(await page.locator('.os-page [data-home-key="s:store"]').count(), 1, 'Store is on the page');

    // an engine by its menu: Keep in Dock
    const engines = page.locator('[data-os-spare] > .os-app[data-about^="/Engines?id="]');
    const engine = await engines.count() ? await engines.first().getAttribute('data-home-key') : null;
    if (engine) {
      await openDrawer();
      await drawer.locator(`[data-home-key="${engine}"]`).click({ button: 'right' });
      expectEqual(await entry('Keep in Dock').getAttribute('aria-checked'), 'false', 'the engine is not in the dock');
      put = saved();
      await entry('Keep in Dock').click();
      await put;
      expectTrue((await dockKeys()).includes(engine), engine + ' in the dock');
    }

    // the account keeps all of it; an app on the home screen is shown there from the drawer
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await page.locator('.os-page [data-home-key="s:people"], .os-page [data-home-key="s:store"]').count(), 2, 'People and Store on the home screen after a reload');
    const dock = await dockKeys();
    expectTrue(dock.includes('s:backups') && (!engine || dock.includes(engine)), 'the dock after a reload: ' + dock.join(' '));
    await openDrawer();
    await drawer.locator('[data-home-key="s:people"]').click({ button: 'right' });
    expectTrue(!(await menu().innerText()).includes('Add to home screen'), 'People is on the home screen: no Add');
    await entry('Show on the home screen').click();
    await closed();
    expectEqual(await activeKey(), 's:people', 'the focus is on People, on its page');
    await reset();
  });

  await check('All apps in light, dark and on a phone (the button, a swipe up, a long press, a swipe down); without motion it is there at once', async () => {
    for (const [mode, options] of [['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }], ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }], ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }]]) {
      const { ctx, page: p } = await signedIn(options);
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      if (mode === 'dark') { await p.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark')); }
      const d = p.locator('#os-drawer');
      const inside = async loc => { const b = await loc.boundingBox(); const v = p.viewportSize(); return b.x >= -1 && b.y >= 0 && b.x + b.width <= v.width + 1 && b.y + b.height <= v.height + 1; };
      if (mode === 'phone') {
        // a swipe up on the home screen opens it; the keyboard of the phone stays down (the focus is on the first app)
        const cdp = await ctx.newCDPSession(p);
        const touch = async (type, x, y) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: type === 'touchEnd' ? [] : [{ x, y }] });
        await touch('touchStart', 195, 620);
        for (let y = 600; y >= 380; y -= 20) { await touch('touchMove', 197, y); }
        await touch('touchEnd');
        await d.waitFor({ state: 'visible' });
        await settled(p);
        expectEqual(await p.evaluate(() => !!document.activeElement.closest('.os-drawer__grid')), true, 'phone: the focus on an app, not the search');
        expectEqual(await p.evaluate(() => getComputedStyle(document.querySelector('[data-os-drawer-grid]')).gridTemplateColumns.split(' ').length), 4, 'phone: four apps in a row');
        // a long press on an app: its menu
        const app = await d.locator('.os-drawer__grid > [data-home-key]').first().boundingBox();
        await touch('touchStart', app.x + app.width / 2, app.y + 30);
        await p.waitForTimeout(650);
        await touch('touchEnd');
        expectTrue(await p.locator('.os-menu[role=menu]:not([id])').isVisible(), 'phone: a long press shows the menu of the app');
        expectTrue((await p.locator('.os-menu[role=menu]:not([id])').innerText()).includes('Keep in Dock'), 'phone: with Keep in Dock');
        expectTrue(await d.isVisible(), 'phone: the drawer stays open under it');
        await p.keyboard.press('Escape');
        expectTrue(await inside(d.locator('.os-drawer__sheet')), mode + ': the sheet is on the screen');
        expectTrue(await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth) <= 0, mode + ': nothing sideways');
        // full screen on a phone: the sheet has no rounded top and no grip, and a swipe down on its head closes it
        expectEqual(await d.locator('.os-drawer__sheet').evaluate(e => getComputedStyle(e).borderTopLeftRadius), '0px', 'phone: All apps fills the screen');
        const head = await d.locator('.os-drawer__title').boundingBox();
        await touch('touchStart', head.x + head.width / 2, head.y + 4);
        for (let y = head.y + 20; y <= head.y + 260; y += 20) { await touch('touchMove', head.x + head.width / 2, y); }
        await touch('touchEnd');
        await d.waitFor({ state: 'hidden' });
        // the button of the dock, by a tap
        await p.locator('.os-dock__all').tap();
        await d.waitFor({ state: 'visible' });
        await d.locator('[data-os-drawer-close]').tap();
        await d.waitFor({ state: 'hidden' });
      } else {
        await p.click('.os-dock__all');
        await d.waitFor({ state: 'visible' });
        await settled(p);
        expectTrue(await inside(d.locator('.os-drawer__sheet')), mode + ': the sheet is on the screen');
        expectTrue(await d.locator('.os-drawer__grid > [data-home-key]').count() > 5, mode + ': the apps');
        expectTrue(await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth) <= 0, mode + ': nothing sideways');
        const look = await p.evaluate(() => { const s = getComputedStyle(document.querySelector('.os-drawer__sheet')); return s.backdropFilter + ' ' + s.backgroundColor; });
        expectTrue(/blur/.test(look), mode + ': glass: ' + look);
        await d.locator('[data-os-drawer-close]').click();
        await d.waitFor({ state: 'hidden' });
      }
      await ctx.close();
    }
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 }, reducedMotion: 'reduce' });
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    await p.click('.os-dock__all');
    expectEqual(await p.evaluate(() => document.querySelector('.os-drawer__sheet').getAnimations().length), 0, 'no motion: it does not slide');
    await p.keyboard.press('Escape');
    expectTrue(!(await p.locator('#os-drawer').isVisible()), 'no motion: it is gone at once');
    await ctx.close();
  });

  // ---- The taskbar: the dock while a window fills the screen (any that is not put away, not only the one in front)
  const still = p => p.waitForFunction(() => document.querySelector('.os-dock').getAnimations({ subtree: true }).every(a => a.playState === 'finished') && !document.querySelector('.os-window.is-settling'));
  const glassOf = p => p.evaluate(() => {
    const d = document.querySelector('.os-dock');
    const r = d.getBoundingClientRect();
    const s = getComputedStyle(d, '::before');
    return { left: r.left + parseFloat(s.left), right: r.right - parseFloat(s.right), top: r.top, bottom: r.bottom, radius: s.borderTopLeftRadius };
  });

  await check('the taskbar: a window that fills the screen turns the dock into a flat bar along the bottom edge and reaches down to it; the drawer and the menus work there; restored, put away or closed, the dock floats again', async () => {
    for (const [mode, options] of [['light', { viewport: { width: 1360, height: 900 }, colorScheme: 'light' }], ['dark', { viewport: { width: 1360, height: 900 }, colorScheme: 'dark' }]]) {
      const { ctx, page: p } = await signedIn(options);
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
      await p.reload({ waitUntil: 'networkidle' });
      if (mode === 'dark') { await p.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark')); }
      const vp = p.viewportSize();
      const floating = await p.locator('.os-dock').boundingBox();
      const floatingGlass = await glassOf(p);
      expectTrue(floatingGlass.left > 40 && floatingGlass.radius !== '0px', mode + ': the dock floats as it comes');
      await p.click('[data-os-dock] > [data-dock-key="s:store"]');
      await p.waitForFunction(() => location.hash === '#/Store');
      expectEqual(await p.evaluate(() => document.body.classList.contains('os-taskbar')), false, mode + ': a window of its own size: no taskbar');

      await p.locator('.os-window.is-active .os-lights [data-win-max]').click();
      await p.waitForFunction(() => document.body.classList.contains('os-taskbar'));
      await still(p);
      const bar = await p.locator('.os-dock').boundingBox();
      const glass = await glassOf(p);
      expectTrue(Math.abs(bar.y + bar.height - vp.height) <= 1, mode + ': the bar is on the bottom edge: ' + JSON.stringify(bar));
      expectTrue(bar.height < floating.height && bar.y + bar.height > floating.y + floating.height, mode + ': lower than the dock and below where it floated');
      expectTrue(glass.left <= 0.5 && glass.right >= vp.width - 0.5 && glass.radius === '0px', mode + ': its glass the whole width, square: ' + JSON.stringify(glass));
      const win = await p.locator('.os-window.is-active').boundingBox();
      expectTrue(Math.abs(win.y + win.height - bar.y) <= 1 && win.x <= 0.5 && win.width >= vp.width - 0.5, mode + ': the window reaches the bar: ' + JSON.stringify(win));
      const icons = await p.locator('.os-dock .os-dock__all, .os-dock .os-dock__app').evaluateAll(els => els.filter(e => e.getClientRects().length).map(e => e.getBoundingClientRect()).map(r => ({ l: r.left, r: r.right, h: r.height })));
      const mid = (Math.min(...icons.map(i => i.l)) + Math.max(...icons.map(i => i.r))) / 2;
      expectTrue(Math.abs(mid - vp.width / 2) <= 2, mode + ': the icons in the middle');
      expectTrue(icons.every(i => i.h < 48), mode + ': smaller icons');
      expectEqual(await p.locator('[data-os-dock] > [data-dock-key="s:store"].is-front').count(), 1, mode + ': the window in front is marked under its app');
      // the drawer and the menu of the dock in the bar
      await p.click('.os-dock__all');
      await p.locator('#os-drawer').waitFor({ state: 'visible' });
      await p.keyboard.press('Escape');
      await p.locator('#os-drawer').waitFor({ state: 'hidden' });
      await p.locator('[data-os-dock] > [data-dock-key="s:apps"]').click({ button: 'right' });
      expectTrue((await p.locator('.os-menu[role=menu]:not([id])').innerText()).includes('Remove from Dock'), mode + ': the menu of an app in the bar');
      await p.keyboard.press('Escape');

      // restored: the dock floats again where it was
      await p.locator('.os-window.is-active .os-lights [data-win-max]').click();
      await p.waitForFunction(() => !document.body.classList.contains('os-taskbar'));
      await still(p);
      const back = await p.locator('.os-dock').boundingBox();
      expectTrue(Math.abs(back.y - floating.y) <= 1 && Math.abs(back.height - floating.height) <= 1, mode + ': the dock floats again: ' + JSON.stringify(back));
      // filled again, put away, brought back by the dock (still filling the screen: the bar again), closed
      await p.locator('.os-window.is-active .os-lights [data-win-max]').click();
      await p.waitForFunction(() => document.body.classList.contains('os-taskbar'));
      await p.locator('.os-window.is-active .os-lights [data-win-min]').click();
      await p.waitForFunction(() => !document.body.classList.contains('os-taskbar'));
      await p.click('[data-os-dock] > [data-dock-key="s:store"]');
      await p.waitForFunction(() => document.body.classList.contains('os-taskbar'));
      await p.locator('.os-window.is-active .os-lights [data-win-close]').click();
      await p.waitForFunction(() => !document.body.classList.contains('os-taskbar'));
      await ctx.close();
    }
    // on a phone every window fills the screen over the dock: no taskbar
    const { ctx, page: p } = await signedIn({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    await p.locator('[data-os-dock] > [data-dock-key="s:store"]').tap();
    await p.waitForFunction(() => location.hash === '#/Store');
    expectEqual(await p.evaluate(() => document.body.classList.contains('os-taskbar')), false, 'phone: no taskbar');
    await ctx.close();
    // without motion the change has no transition
    const r = await signedIn({ viewport: { width: 1360, height: 900 }, reducedMotion: 'reduce' });
    await r.page.goto(BASE + '/', { waitUntil: 'networkidle' });
    // (the toolkit leaves a duration of a hundredth of a millisecond)
    expectEqual(await r.page.evaluate(() => { const s = getComputedStyle(document.querySelector('.os-dock')); return s.transitionProperty === 'none' || s.transitionDuration.split(',').every(t => parseFloat(t) < 0.001); }), true, 'no motion: no transition');
    await r.ctx.close();
  });
}

// The Mattiverse account (docs/SERVICES.md "Linking a MatOS"): against a local dotnet run of MatOS Services on MATOS_E2E_CLOUD_PORT, which the MatOS under test
// reaches as http://host.docker.internal:<port>. An account is made and confirmed in the portal, MatOS signs in with it (the code, confirmed in the portal: MatOS
// never sees the password), gets a free address of the account, the portal shows both, MatOS unlinks, and the account is deleted (its address goes with it).
// The menu of an icon with a window open (docs/ARCHITECTURE.md "The home screen", "The menu of an open app"): its window's actions first, then the icon's own;
// Fill the screen, Restore and Close from the dock; the window's own menu on its bar; the keys (Shift+F10, the arrows, Escape); an icon without a window keeps Open.
async function homeIconMenu(signedIn) {
  await check('the menu of an open app\'s icon: its window first (to the front, minimize, fill the screen or restore, reload, a new tab, close), then the icon\'s own; the bar of a window has its menu; the keys', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 } });
    try {
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
      await p.reload({ waitUntil: 'networkidle' });
      const icon = p.locator('[data-os-dock] > [data-dock-key="s:store"]');
      const menu = p.locator('.os-menu[role=menu]:not([id])');
      const entries = () => menu.locator('.os-menu__item').allTextContents().then(l => l.map(t => t.trim()));
      const choose = async text => { await menu.locator('.os-menu__item', { hasText: text }).first().click(); await menu.waitFor({ state: 'detached' }).catch(() => {}); };

      // without a window: Open, as before
      await icon.click({ button: 'right' });
      await menu.waitFor();
      let list = await entries();
      expectTrue(list.includes('Open') && !list.includes('Close window'), 'no window: Open (' + list.join(', ') + ')');
      await p.keyboard.press('Escape');

      // with its window: the window first, then the icon's own
      await icon.click();
      await p.waitForFunction(() => location.hash === '#/Store');
      await icon.click({ button: 'right' });
      await menu.waitFor();
      list = await entries();
      const want = ['Minimize', 'Fill the screen', 'Reload', 'Open in a new tab', 'Close window'];
      expectEqual(want.map(w => list.indexOf(w) >= 0), want.map(() => true), 'the window\'s actions (' + list.join(', ') + ')');
      expectTrue(list.indexOf('Close window') < list.indexOf('Remove from Dock'), 'then the icon\'s own (Remove from Dock)');
      expectEqual(list.filter(t => t === 'Open in a new tab').length, 1, 'Open in a new tab once');
      await choose('Fill the screen');
      await p.waitForFunction(() => document.querySelector('.os-window.is-active.is-max'));
      await icon.click({ button: 'right' });
      await menu.waitFor();
      expectTrue((await entries()).includes('Restore'), 'filling the screen: Restore');
      await choose('Restore');
      await p.waitForFunction(() => !document.querySelector('.os-window.is-max'));

      // the bar of the window: its own menu (where it goes)
      await p.locator('.os-window.is-active .os-window__bar').click({ button: 'right', position: { x: 300, y: 20 } });
      await menu.waitFor();
      expectTrue((await entries()).includes('Left half'), 'the menu of the bar of the window');
      await p.keyboard.press('Escape');

      // the keys: Shift+F10 on the icon, the arrows, Escape
      await icon.focus();
      await p.keyboard.press('Shift+F10');
      await menu.waitFor();
      const first = await p.evaluate(() => document.activeElement.textContent.trim());
      await p.keyboard.press('ArrowDown');
      const second = await p.evaluate(() => document.activeElement.textContent.trim());
      expectTrue(first && second && first !== second, 'the arrows walk the menu (' + first + ' → ' + second + ')');
      await p.keyboard.press('Escape');
      await menu.waitFor({ state: 'detached' });

      // Close window from the menu of the icon: the window and the dot under the icon go
      await icon.click({ button: 'right' });
      await menu.waitFor();
      await choose('Close window');
      await p.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
      expectEqual(await p.locator('[data-os-dock] > [data-dock-key="s:store"].is-running').count(), 0, 'the dot under the icon goes');
    } finally {
      await ctx.close();
    }
  });
}

// The window of a launcher (docs/ARCHITECTURE.md "What the apps add", "A launcher's window is the launcher's"): it has the launcher's name and picture in its bar,
// its icon in the dock, the loading screen and the status bar, also on another page of the app and after a reload of the home screen; an app's own icon opens a
// window with the title of its page, as before. A launcher on the home screen is used; without one (no installed app contributes launchers) the home screen as the
// server sends it gets one for an installed app, drawn as Index.cshtml draws a launcher (its window /Apps/Open?id=&path=, its own picture); without an installed app it is skipped.
// A phone like a phone (the owner, 2026-12-03: "the apps cannot be moved", "the texts of the widgets get selected, one sees it is a browser"):
// a long press opens the menu, and moving the finger on without lifting it closes the menu, begins editing and drags the app; a long press on a widget
// selects nothing.
async function homeTouch(signedIn) {
  await check('a phone: an app held and moved without lifting the finger is dragged (the menu closes, editing begins), and a long press selects no text', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    const token = () => p.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    expectEqual((await p.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: await token() } })).status(), 204, 'the home screen as it comes');
    await p.reload({ waitUntil: 'networkidle' });
    try {
      const cdp = await ctx.newCDPSession(p);
      const touch = (type, x, y) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: type === 'touchEnd' ? [] : [{ x, y, id: 1 }] });
      // a long press on a widget: its menu, no selection, no callout
      const w = await p.locator('.os-page:visible > .os-widget').first().boundingBox();
      await touch('touchStart', w.x + w.width / 2, w.y + w.height / 2);
      await p.waitForTimeout(700);
      await touch('touchEnd');
      expectEqual(await p.evaluate(() => String(getSelection())), '', 'a long press on a widget selects nothing');
      // the whole home screen, not only its things (the dock, the empty screen, the headings of the drawer), but a field stays text
      expectEqual(await p.evaluate(() => [document.body, document.querySelector('.os-bottom'), document.querySelector('.os-drawer__title')].map(e => getComputedStyle(e).userSelect)), ['none', 'none', 'none'], 'nothing of the home screen is text to select');
      expectEqual(await p.evaluate(() => getComputedStyle(document.querySelector('.os input[type=search]')).userSelect), 'text', 'a field stays text');
      await p.keyboard.press('Escape');
      await p.waitForFunction(() => !document.querySelector('.os-menu[role=menu]:not([hidden])'));
      // an app held, then moved onto another: the menu closes, editing begins, the app follows the finger and they make a folder
      const apps = p.locator('.os-page:visible > a.os-app[data-home-key]');
      const [one, two] = [await apps.nth(0).getAttribute('data-home-key'), await apps.nth(1).getAttribute('data-home-key')];
      const a = await apps.nth(0).boundingBox(), t = await apps.nth(1).boundingBox();
      const ax = a.x + a.width / 2, ay = a.y + a.height / 2 - 10, tx = t.x + t.width / 2, ty = t.y + t.height / 2 - 10;
      await touch('touchStart', ax, ay);
      await p.waitForTimeout(700);
      expectTrue(await p.isVisible('.os-menu[role=menu]:not([hidden])'), 'the long press opens the menu of the app');
      for (let i = 1; i <= 12; i++) { await touch('touchMove', ax + (tx - ax) * i / 12, ay + (ty - ay) * i / 12); await p.waitForTimeout(30); }
      const during = await p.evaluate(() => ({ editing: document.body.classList.contains('os-editing'), ghost: !!document.querySelector('.os-ghost'), menu: !!document.querySelector('.os-menu[role=menu]:not([hidden])') }));
      expectEqual(during, { editing: true, ghost: true, menu: false }, 'moving the finger on: editing, the app follows, the menu closed');
      const put = p.waitForResponse(r => r.url().endsWith('/api/home') && r.request().method() === 'PUT');
      await touch('touchEnd');
      await put;
      const folder = await p.evaluate(([one, two]) => {
        const f = document.querySelector('.os-folder[data-folder-key]:not([hidden])');
        return f ? [...f.querySelectorAll('[data-home-key]')].map(e => e.getAttribute('data-home-key')).sort() : null;
      }, [one, two]);
      expectEqual(folder, [one, two].sort(), 'dropped on the other app: a folder of both');
    } finally {
      await p.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: await token() } }).catch(() => {});
      await ctx.close();
    }
  });
}

async function homeLauncherWindow(signedIn) {
  await check('the window of a launcher keeps the launcher\'s name and picture: the bar, the dock, the loading screen, the status bar, another page of the app, a reload of the home screen; an app\'s own icon as before', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 } });
    try {
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
      // a launcher's tile is titled "<launcher> · <app> · <state>": only one named otherwise than its app proves anything (the old code named the window after the app)
      const launchers = () => p.evaluate(() => [...document.querySelectorAll('.os-page .os-app[data-window-name]:not([target="_blank"])')].map(a => ({
        name: a.getAttribute('data-window-name'), window: a.getAttribute('data-window'), app: (a.getAttribute('title') || '').split(' · ')[1] || '',
      })));
      const differs = l => l && l.app && l.name !== l.app;
      let launcher = (await launchers()).find(differs);
      const plain = await p.evaluate(() => {
        const a = document.querySelector('.os-page .os-app[data-window^="/Apps/Open?id="]:not([data-window-name])');
        return a ? { name: a.getAttribute('data-title'), window: a.getAttribute('data-window') } : null;
      });
      // The home screen as the server sends it (also what it fetches to refresh itself), changed for the check: `inject` adds a launcher, `strip` takes the
      // launcher's icons off it (the home screen and the dock), to see that a restored window has its name from sessionStorage and not from the page.
      const esc = s => s.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
      const attr = s => s.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;');
      let inject = null;
      let strip = null;
      await ctx.route(u => u.pathname === '/', async route => {
        if (!inject && !strip) { await route.continue(); return; }
        const r = await route.fetch();
        let html = await r.text();
        if (inject && !strip) { html = html.replace(inject.own, m => m + inject.tile); }
        if (strip) { html = html.replace(strip, ''); }
        await route.fulfill({ response: r, body: html });
      });
      if (!launcher) {
        if (!plain) { console.log('  skip  no installed app: the window of a launcher is not checked'); return; }
        // a launcher of that app as Index.cshtml draws one, right after the app's icon, named otherwise than the app
        const id = /id=(\d+)/.exec(plain.window)[1];
        const label = plain.name === 'E2E launcher' ? 'E2E launcher 2' : 'E2E launcher';
        inject = {
          own: new RegExp('<a class="os-app[^"]*"[^>]*data-window="' + esc(attr(plain.window)) + '"[^>]*>[\\s\\S]*?</a>'),
          tile: `<a class="os-app" href="/Apps/Open?id=${id}&amp;path=%2F" data-window="/Apps/Open?id=${id}&amp;path=%2F" data-title="${label}" data-window-name="${label}" data-app-key="app-${id}-e2e" data-home-key="a:e2e/launcher" title="${label} · ${attr(plain.name)} · e2e">`
            + `<span class="os-app__icon"><span class="mv-appicon" aria-hidden="true"><img src="/img/logo.svg" alt="" /></span></span><span class="os-app__label">${label}</span></a>`,
        };
        await p.reload({ waitUntil: 'networkidle' });
        launcher = (await launchers()).find(differs);
        expectTrue(launcher, 'the launcher put on the home screen for the check');
      }
      const appName = launcher.app;
      expectTrue(launcher.name !== appName, 'the launcher checked is named otherwise than its app (' + launcher.name + ' vs ' + appName + ')');

      // what the window shows of itself; a picture is the same as the launcher's (an image by its address: an icon the browser cannot reach falls back alike)
      const state = () => p.evaluate(want => {
        const key = el => { if (!el) { return null; } const img = el.querySelector('img'); return img ? 'img:' + img.src : el.outerHTML; };
        const win = document.querySelector('.os-window.is-active');
        const tile = [...document.querySelectorAll('.os-app[data-window-name]')].find(a => a.getAttribute('data-window') === want);
        const id = win && win.id.replace('os-window-', '');
        const entry = id ? document.querySelector('.os-dock__win[data-win-id="' + id + '"]') : null;
        const pinned = [...document.querySelectorAll('[data-os-dock] .os-dock__app[data-window]')].some(a => a.getAttribute('data-window') === want);
        return {
          title: win ? win.querySelector('[data-win-title]').textContent : null,
          entry: entry ? [entry.getAttribute('data-title'), entry.getAttribute('data-tip')] : (pinned ? 'pinned' : null),
          status: (document.querySelector('[data-os-active]') || {}).textContent,
          loading: win ? win.querySelector('[data-win-loading-text]').textContent : null,
          pics: win ? [key(win.querySelector('[data-win-icon] > *')), entry ? key(entry.firstElementChild) : 'pinned', key(win.querySelector('[data-win-loading-icon] > *'))] : [],
          tile: tile ? key(tile.querySelector('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico')) : null,
        };
      }, launcher.window);
      const loadedIn = () => p.waitForFunction(() => { const w = document.querySelector('.os-window.is-active'); return w && !w.classList.contains('is-loading'); }, null, { timeout: 30000 });
      const settled = () => p.waitForFunction(want => {
        const key = el => { if (!el) { return null; } const img = el.querySelector('img'); return img ? 'img:' + img.src : el.outerHTML; };
        const win = document.querySelector('.os-window.is-active');
        const tile = [...document.querySelectorAll('.os-app[data-window-name]')].find(a => a.getAttribute('data-window') === want);
        return win && tile && key(win.querySelector('[data-win-icon] > *')) === key(tile.querySelector('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico'));
      }, launcher.window, { timeout: 5000 }).catch(() => {});
      // picture: false where the launcher is not on the page (its picture comes from there)
      const expectLauncher = async (when, picture = true) => {
        if (picture) { await settled(); }
        const s = await state();
        expectEqual([s.title, s.status], [launcher.name, launcher.name], when + ': the bar and the status bar name the launcher (not ' + appName + ')');
        expectTrue(s.entry === 'pinned' || JSON.stringify(s.entry) === JSON.stringify([launcher.name, launcher.name]), when + ': its icon in the dock names the launcher (' + JSON.stringify(s.entry) + ')');
        expectEqual(s.loading, 'Loading ' + launcher.name + '…', when + ': the loading screen names the launcher');
        if (picture) {
          expectTrue(s.tile && s.pics.every(k => k === 'pinned' || k === s.tile), when + ': the launcher\'s picture in the bar, the dock and the loading screen (' + JSON.stringify(s.pics) + ' vs ' + s.tile + ')');
        }
      };
      const kept = () => p.evaluate(want => (JSON.parse(sessionStorage.getItem('matos.os.windows') || '[]').find(k => k.app === want) || {}).name, launcher.window);

      // opened from the launcher
      await p.evaluate(want => [...document.querySelectorAll('.os-page .os-app[data-window-name]')].find(a => a.getAttribute('data-window') === want).click(), launcher.window);
      await loadedIn();
      await expectLauncher('opened');

      // another page of the app in the window (here: the app's own start), its title is the app's: the window keeps the launcher's name
      const frame = p.frame({ name: await p.locator('.os-window.is-active iframe').getAttribute('name') });
      const other = '/Apps/Open?id=' + /id=(\d+)/.exec(launcher.window)[1];
      await Promise.all([frame.waitForNavigation({ timeout: 30000 }), frame.evaluate(u => { location.href = u; }, other)]);
      await p.waitForFunction(u => JSON.parse(sessionStorage.getItem('matos.os.windows') || '[]').some(k => k.url === u), other, { timeout: 15000 });
      await loadedIn();
      await expectLauncher('another page of the app');

      // a reload of the home screen brings the window back as it was
      await p.reload({ waitUntil: 'networkidle' });
      await p.locator('.os-window.is-active').waitFor({ timeout: 15000 });
      await loadedIn();
      // (its address, #/Apps/Open?id=&path=%2F..., finds the window restored: no second one under the app's name)
      expectEqual(await p.locator('.os-window').count(), 1, 'after a reload of the home screen: the one window, not a second for its address');
      await expectLauncher('after a reload of the home screen');

      // a reload of a home screen without the launcher (taken off it meanwhile): the window has its name from what this tab kept (sessionStorage), not from the page
      expectEqual(await kept(), launcher.name, 'the name of the launcher\'s window is kept in sessionStorage');
      strip = new RegExp('<a [^>]*data-window="' + esc(attr(launcher.window)) + '"[^>]*>[\\s\\S]*?</a>', 'g');
      await p.reload({ waitUntil: 'networkidle' });
      expectEqual(await p.evaluate(want => [...document.querySelectorAll('[data-window]')].filter(a => a.getAttribute('data-window') === want).length, launcher.window), 0,
        'the launcher is off the home screen for the check');
      await p.locator('.os-window.is-active').waitFor({ timeout: 15000 });
      await loadedIn();
      expectEqual(await p.locator('.os-window').count(), 1, 'after a reload without the launcher: the one window');
      await expectLauncher('after a reload without the launcher', false);
      strip = null;
      await p.reload({ waitUntil: 'networkidle' });
      await p.locator('.os-window.is-active').waitFor({ timeout: 15000 });
      await p.locator('.os-window.is-active .os-lights [data-win-close]').click();
      await p.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);

      // the address of the launcher's window in a new tab (a bookmark; Forward after the window was closed), as the home screen writes it (path=%2F...):
      // the window is the launcher's (its name and picture), and a click on the launcher brings that window, not a second one
      const fresh = await ctx.newPage();
      try {
        await fresh.goto(BASE + '/#' + launcher.window, { waitUntil: 'networkidle' });
        await fresh.locator('.os-window.is-active').waitFor({ timeout: 15000 });
        await fresh.waitForFunction(() => { const w = document.querySelector('.os-window.is-active'); return w && !w.classList.contains('is-loading'); }, null, { timeout: 30000 });
        const seen = await fresh.evaluate(want => {
          const win = document.querySelector('.os-window.is-active');
          const id = win.id.replace('os-window-', '');
          const entry = document.querySelector('.os-dock__win[data-win-id="' + id + '"]');
          const pinned = [...document.querySelectorAll('[data-os-dock] .os-dock__app[data-window]')].some(a => a.getAttribute('data-window') === want);
          const kept = JSON.parse(sessionStorage.getItem('matos.os.windows') || '[]');
          return {
            title: win.querySelector('[data-win-title]').textContent,
            entry: entry ? entry.getAttribute('data-title') : (pinned ? 'pinned' : null),
            key: kept.length === 1 ? kept[0].app : JSON.stringify(kept),
          };
        }, launcher.window);
        expectEqual(seen.title, launcher.name, 'from its address: the bar names the launcher (not ' + appName + ')');
        expectTrue(seen.entry === 'pinned' || seen.entry === launcher.name, 'from its address: its icon in the dock names the launcher (' + seen.entry + ')');
        expectEqual(seen.key, launcher.window, 'from its address: the window is the launcher\'s (its key as the launcher\'s data-window)');
        await fresh.evaluate(want => [...document.querySelectorAll('.os-page .os-app[data-window-name]')].find(a => a.getAttribute('data-window') === want).click(), launcher.window);
        await fresh.waitForTimeout(600);
        expectEqual(await fresh.locator('.os-window').count(), 1, 'from its address, then a click on the launcher: the one window, not a second');
      } finally {
        await fresh.close().catch(() => {});
      }

      // an app's own icon: the title of its page (the app's name), as before
      if (plain) {
        await p.evaluate(want => [...document.querySelectorAll('.os-page .os-app[data-window]')].find(a => a.getAttribute('data-window') === want).click(), plain.window);
        await loadedIn();
        await p.waitForFunction(() => JSON.parse(sessionStorage.getItem('matos.os.windows') || '[]').length === 1);
        const s = await state();
        expectEqual(s.title, plain.name, 'an app\'s own icon: the title of its page');
        expectEqual(await p.evaluate(() => JSON.parse(sessionStorage.getItem('matos.os.windows'))[0].name), null, 'and no name of a launcher kept');
      }
    } finally {
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows')).catch(() => {});
      await ctx.close();
    }
  });
}

// A window that loads (docs/ARCHITECTURE.md "The home screen", "A window that loads"): pages slowed down or refused by the browser's own routing (no change to
// MatOS): the icon of the app over the window while it opens, gone once the page is there; a page that cannot load says so and Reload brings it; a page that takes
// long says "still loading"; a link inside a window shows the thin bar until the next page is there; a click on an icon bounces it.
async function homeLoading(signedIn) {
  await check('a window that loads: its icon in a ring while it opens, a thin bar while a page in it loads, "still loading" after a while, a page that cannot load says so; an icon clicked bounces', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 } });
    const wait = ms => new Promise(r => setTimeout(r, ms));
    // the documents of the frames: /Jobs and /Users slowed, /Tasks refused until it is allowed again, /Files slower than the hint
    let refuse = true;
    await ctx.route(/\/(Jobs|Users|Tasks|Files)(\?|$)/, async route => {
      const r = route.request();
      if (r.resourceType() !== 'document' || r.frame() === p.mainFrame()) { return route.continue(); }
      const path = new URL(r.url()).pathname;
      if (path === '/Tasks' && refuse) { return route.abort('connectionrefused'); }
      await wait(path === '/Files' ? 11500 : 1800);
      return route.continue().catch(() => {});
    });
    try {
      await p.goto(BASE + '/', { waitUntil: 'networkidle' });
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
      await p.reload({ waitUntil: 'networkidle' });
      const box = () => p.locator('.os-window.is-active [data-win-loading]');
      const bar = () => p.locator('.os-window.is-active [data-win-progress]');
      const openFromMenu = async href => { await p.click('.os-status__brand'); await p.click(`#os-brand-menu [data-window="${href}"]`); };

      // opening: at once the icon in its ring, gone once the page is there
      await openFromMenu('/Jobs');
      await box().waitFor({ state: 'visible', timeout: 1500 });
      expectEqual(await p.locator('.os-window.is-active [data-win-loading-icon] > *').count(), 1, 'the icon of the page in the ring');
      expectTrue(await bar().isVisible(), 'and the thin bar');
      await box().waitFor({ state: 'hidden', timeout: 15000 });
      expectEqual([await bar().isVisible(), await p.locator('.os-window.is-active.is-loading').count()], [false, 0], 'loaded: nothing of it is left');

      // a link inside the window: the thin bar until the next page is there, the page before stays seen
      const frame = p.frame({ name: await p.locator('.os-window.is-active iframe').getAttribute('name') });
      await frame.evaluate(() => { location.href = '/Users'; });
      await bar().waitFor({ state: 'visible', timeout: 1500 });
      expectEqual(await box().isVisible(), false, 'a link: the page before stays seen');
      await bar().waitFor({ state: 'hidden', timeout: 15000 });
      await p.locator('.os-window.is-active .os-lights [data-win-close]').click();

      // a page that cannot load: the message, Reload brings it once it can
      await openFromMenu('/Tasks');
      await p.locator('.os-window.is-active [data-win-loading].is-failed').waitFor({ timeout: 15000 });
      expectTrue(/could not be loaded/.test(await p.locator('.os-window.is-active [data-win-loading-text]').innerText()), 'it says so');
      expectTrue(await p.locator('.os-window.is-active [data-win-loading-actions] [data-win-reload]').isVisible(), 'and offers Reload');
      refuse = false;
      await p.locator('.os-window.is-active [data-win-loading-actions] [data-win-reload]').click();
      await box().waitFor({ state: 'hidden', timeout: 15000 });
      expectEqual(await p.locator('.os-window.is-active [data-win-loading].is-failed').count(), 0, 'Reload: the page is there');
      await p.locator('.os-window.is-active .os-lights [data-win-close]').click();

      // a page that takes long: "still loading" with Reload and Open in a new tab, gone once it is there
      await p.locator('.os-page [data-home-key="s:files"]').click();
      await p.locator('.os-window.is-active [data-win-loading].is-slow').waitFor({ timeout: 12000 });
      expectTrue(/still loading/i.test(await p.locator('.os-window.is-active [data-win-loading-text]').innerText()), 'still loading');
      expectEqual(await p.locator('.os-window.is-active [data-win-loading-actions] button').count(), 2, 'Reload and Open in a new tab');
      await box().waitFor({ state: 'hidden', timeout: 15000 });
      await p.locator('.os-window.is-active .os-lights [data-win-close]').click();

      // an icon clicked bounces at once
      await p.locator('[data-os-dock] > [data-dock-key="s:store"]').click();
      expectEqual(await p.evaluate(() => document.querySelector('[data-os-dock] > [data-dock-key="s:store"]').classList.contains('is-launching')), true, 'the icon of the dock bounces');
      await p.waitForFunction(() => location.hash === '#/Store');
    } finally {
      await ctx.close();
    }
  });
}

// Free positioning (docs/ARCHITECTURE.md "The home screen", "Cells"): an app dragged to an empty cell with a gap before it stays there, also after a reload; one
// dragged onto it takes its cell and it moves aside to the nearest free one; the arrow keys move a thing while editing; a phone keeps everything on the screen
// (its own arrangement, nothing outside a page, nothing on top of another). Removes what it changed (DELETE /api/home).
async function homeCells(signedIn) {
  await check('free positioning: an app dragged to an empty cell keeps it with a gap before it, also after a reload; another dropped on it moves it aside; the arrow keys move it; a phone shows everything', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 } });
    const token = () => p.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    const saved = () => { const s = p.waitForResponse(r => r.url().endsWith('/api/home') && r.request().method() === 'PUT'); s.catch(() => {}); return s; };
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    await p.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: await token() } });
    try {
      await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
      await p.reload({ waitUntil: 'networkidle' });
      // the grid of the first page and a free cell with a free cell before it (a gap), and an app of it
      const grid = () => p.evaluate(() => {
        const page = document.querySelector('.os-page');
        const cs = getComputedStyle(page);
        const cols = parseInt(cs.getPropertyValue('--os-cols'), 10);
        const gapX = parseFloat(cs.columnGap), gapY = parseFloat(cs.rowGap), rowH = parseFloat(cs.gridAutoRows);
        const box = page.getBoundingClientRect();
        const left = box.left + parseFloat(cs.paddingLeft), top = box.top + parseFloat(cs.paddingTop);
        const colStep = (box.width - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight) - gapX * (cols - 1)) / cols + gapX;
        const rows = Math.floor((page.clientHeight - parseFloat(cs.paddingTop) - parseFloat(cs.paddingBottom) + gapY) / (rowH + gapY));
        const taken = new Set();
        const things = [...page.querySelectorAll(':scope > [data-home-key]')].map(t => {
          // the cell is in the classes os-at-N and os-row-N (js/os.js flow()), the span in the size of a widget
          const num = re => { const m = [...t.classList].map(n => re.exec(n)).find(Boolean); return m ? parseInt(m[1], 10) - 1 : -1; };
          const c = num(/^os-at-(\d+)$/), r = num(/^os-row-(\d+)$/);
          const w = t.classList.contains('os-w4x2') ? 4 : t.classList.contains('os-w2') || t.classList.contains('os-w2x2') ? 2 : 1;
          const h = t.classList.contains('os-w4x2') || t.classList.contains('os-w2x2') ? 2 : 1;
          for (let y = r; y < r + h; y++) { for (let x = c; x < c + w; x++) { taken.add(x + ',' + y); } }
          return { key: t.getAttribute('data-home-key'), app: t.classList.contains('os-app') && !t.hasAttribute('data-os-fixed'), c, r };
        });
        return { cols, rows, colStep, rowStep: rowH + gapY, left, top, things, taken: [...taken] };
      });
      let g = await grid();
      const free = (c, r) => !g.taken.includes(c + ',' + r);
      let target = null;
      for (let r = g.rows - 1; r >= 0 && !target; r--) { for (let c = g.cols - 1; c >= 1; c--) { if (free(c, r) && free(c - 1, r)) { target = { c, r }; break; } } }
      expectTrue(target, 'a free cell with a gap before it on the first page');
      const mover = g.things.filter(t => t.app).pop();
      expectTrue(mover, 'an app on the first page');
      const at = (c, r) => ({ x: g.left + c * g.colStep + 6, y: g.top + r * g.rowStep + 6 });
      const drag = async (key, to) => {
        const b = await p.locator(`.os-page [data-home-key="${key}"]`).boundingBox();
        await p.mouse.move(b.x + 6, b.y + 6);
        await p.mouse.down();
        await p.mouse.move(b.x + 20, b.y + 14, { steps: 3 });
        await p.mouse.move(to.x, to.y, { steps: 16 });
        await p.mouse.move(to.x + 1, to.y + 1, { steps: 2 });
        await p.waitForTimeout(150);
        const put = saved();
        await p.mouse.up();
        return (await put).request().postDataJSON();
      };
      const cellOf = key => p.evaluate(k => {
        const t = document.querySelector(`.os-page [data-home-key="${k}"]`);
        if (!t) { return null; }
        const num = re => { const m = [...t.classList].map(n => re.exec(n)).find(Boolean); return m ? parseInt(m[1], 10) - 1 : -1; };
        return [num(/^os-at-(\d+)$/), num(/^os-row-(\d+)$/), [...document.querySelectorAll('.os-page')].indexOf(t.parentNode)];
      }, key);
      let body = await drag(mover.key, at(target.c, target.r));
      expectEqual(await cellOf(mover.key), [target.c, target.r, 0], 'dropped on the free cell');
      expectEqual(body.cells && body.cells[String(g.cols)] && body.cells[String(g.cols)][mover.key], [target.c, target.r], 'the cell is saved');
      const cells0 = await p.evaluate(() => [...document.querySelectorAll('.os-pages > .os-page:first-child > [data-home-key]')].map(t => {
        const num = re => { const m = [...t.classList].map(n => re.exec(n)).find(Boolean); return m ? parseInt(m[1], 10) - 1 : -1; };
        return num(/^os-at-(\d+)$/) + ',' + num(/^os-row-(\d+)$/);
      }));
      expectEqual(cells0.includes((target.c - 1) + ',' + target.r), false, 'the cell before it stays a gap');
      await p.reload({ waitUntil: 'networkidle' });
      expectEqual(await cellOf(mover.key), [target.c, target.r, 0], 'after a reload: still there');
      // another app dropped on it: takes the cell, the first moves aside to the nearest free cell
      g = await grid();
      const other = g.things.filter(t => t.app && t.key !== mover.key)[0];
      body = await drag(other.key, at(target.c, target.r));
      expectEqual((await cellOf(other.key)).slice(0, 2), [target.c, target.r], 'the other takes the cell');
      const moved = await cellOf(mover.key);
      expectTrue(moved && Math.abs(moved[0] - target.c) + Math.abs(moved[1] - target.r) <= 2, 'the first moved aside, near (' + moved + ')');
      expectEqual(await p.locator('.os-folderbtn[data-home-key^="f:"]:not([data-home-key="f:system"])').count(), 0, 'no folder made: it was dropped beside its middle');
      // the arrow keys while editing
      await p.evaluate(() => document.querySelector('#os-brand-menu [data-os-do="edit"]').click());
      await p.waitForFunction(() => document.body.classList.contains('os-editing'));
      const before = await cellOf(other.key);
      await p.locator(`.os-page [data-home-key="${other.key}"]`).focus();
      const put = saved();
      await p.keyboard.press(before[0] > 0 ? 'ArrowLeft' : 'ArrowRight');
      await put;
      const after = await cellOf(other.key);
      expectEqual([Math.abs(after[0] - before[0]), after[1]], [1, before[1]], 'one cell across');
      await p.locator('[data-os-done]').click();
      // a phone: its own grid, everything on a page and inside it, nothing on top of another
      await p.setViewportSize({ width: 390, height: 844 });
      await p.waitForTimeout(500);
      const check = await p.evaluate(() => {
        const out = { outside: [], overlap: 0, count: 0 };
        const boxes = [];
        document.querySelectorAll('.os-page > [data-home-key]').forEach(t => {
          if (!t.offsetParent) { return; }
          const pr = t.parentNode.getBoundingClientRect(), r = t.getBoundingClientRect();
          out.count++;
          if (r.left < pr.left - 1 || r.right > pr.right + 1 || r.top < pr.top - 1 || r.bottom > pr.bottom + 1) { out.outside.push(t.getAttribute('data-home-key')); }
          boxes.forEach(b => { if (b.p === t.parentNode && r.left < b.r.right - 1 && b.r.left < r.right - 1 && r.top < b.r.bottom - 1 && b.r.top < r.bottom - 1) { out.overlap++; } });
          boxes.push({ p: t.parentNode, r });
        });
        out.wide = document.documentElement.scrollWidth - document.documentElement.clientWidth;
        out.tall = document.documentElement.scrollHeight - document.documentElement.clientHeight;
        return out;
      });
      expectTrue(check.count > 0, 'phone: things on the pages');
      expectEqual([check.outside, check.overlap, check.wide <= 0, check.tall <= 0], [[], 0, true, true], 'phone: everything inside its page, nothing on another, no scrolling');
    } finally {
      await p.request.delete(BASE + '/api/home', { headers: { RequestVerificationToken: await token() } }).catch(() => {});
      await ctx.close();
    }
  });
}

// MatOS installed as an app (docs/ARCHITECTURE.md "The home screen", "Installed as an app"). A browser here cannot install it, so what differs is put in place:
// the inset a device keeps at the top (a phone's clock, a notch, an app drawn edge to edge) through CDP, and the theme switched from the status bar, by the
// device and from another tab of the same browser (the storage event). On a larger screen the status bar keeps clear of the inset from the first paint, its
// buttons and its clock on one line, the windows below it. A phone has no status bar (it shows its own clock): nothing hides under the inset, and the app
// MatOS (the planet, first in the dock, never removed) opens the panel with what the status bar has. The theme changes everything in place, the windows and the
// bar of the browser (theme-color) too, without a reload.
async function homeInstalled(signedIn) {
  const CHROME_LIGHT = '#f6f6f8', CHROME_DARK = '#1c1c20';
  const PHONE = { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true };
  const geometry = p => p.evaluate(() => {
    const box = s => { const e = document.querySelector(s); if (!e || !e.offsetParent) { return null; } const r = e.getBoundingClientRect(); return { top: r.top, bottom: r.bottom, mid: r.top + r.height / 2 }; };
    return { bar: box('.os-status'), brand: box('.os-status__brand'), bell: box('.os-bell'), clock: box('.os-status__clock'), avatar: box('.os-status__end [data-os-menu="os-user-menu"]') };
  });
  const inLine = (g, inset, height, what) => {
    expectTrue(g.bar, what + ': the status bar is shown');
    expectEqual(Math.round(g.bar.top), 0, what + ': the bar at the top');
    expectEqual(Math.round(g.bar.bottom), inset + height, what + ': the bar is its own height below the inset');
    for (const part of ['brand', 'bell', 'clock', 'avatar']) {
      expectTrue(g[part], what + ': ' + part + ' is shown');
      expectTrue(g[part].top >= inset - 0.5, what + ': ' + part + ' is below the inset (' + Math.round(g[part].top) + ')');
      expectTrue(g[part].bottom <= g.bar.bottom + 0.5, what + ': ' + part + ' is inside the bar (' + Math.round(g[part].bottom) + ' > ' + Math.round(g.bar.bottom) + ')');
      expectTrue(Math.abs(g[part].mid - (inset + height / 2)) <= 2, what + ': ' + part + ' is on the line of the clock (' + Math.round(g[part].mid) + ')');
    }
  };
  const withInset = async (options, inset) => {
    const s = await signedIn(options);
    const cdp = await s.ctx.newCDPSession(s.page);
    await cdp.send('Emulation.setSafeAreaInsetsOverride', { insets: { top: inset, bottom: inset ? 20 : 0 } });
    await s.page.goto(BASE + '/', { waitUntil: 'domcontentloaded' });
    await s.page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    return s;
  };
  const closeWindow = async (p, tap) => {
    const x = p.locator('.os-window.is-active [data-win-close]:visible').first();
    if (tap) { await x.tap(); } else { await x.click(); }
    await p.waitForFunction(() => !document.querySelector('.os-window'));
  };

  await check('installed as an app, a larger screen: the status bar keeps clear of the inset at the top from the first paint, its buttons and the clock on one line, the windows below it', async () => {
    for (const inset of [0, 32]) {
      const { ctx, page: p } = await withInset({ viewport: { width: 1360, height: 900 } }, inset);
      // the first paint: nothing opened or closed yet (the stylesheets block the paint, so the layout at DOMContentLoaded is the one painted)
      inLine(await geometry(p), inset, 34, 'inset ' + inset + ', first paint');
      await p.click('[data-os-dock] > [data-dock-key="s:store"]');
      await p.waitForFunction(() => location.hash === '#/Store');
      const top = await p.evaluate(() => document.querySelector('.os-window.is-active').getBoundingClientRect().top);
      expectTrue(top >= inset + 34 - 0.5, 'inset ' + inset + ': the window is below the bar (' + Math.round(top) + ')');
      inLine(await geometry(p), inset, 34, 'inset ' + inset + ', a window open');
      await closeWindow(p, false);
      inLine(await geometry(p), inset, 34, 'inset ' + inset + ', closed again');
      // no app MatOS here: the status bar has all of it
      expectEqual(await p.locator('[data-dock-key="s:matos"]:visible, [data-home-key="s:matos"]:visible').count(), 0, 'inset ' + inset + ': no app MatOS on a larger screen');
      await ctx.close();
    }
  });

  await check('installed as an app, a phone: no status bar (the phone shows its own clock), nothing under the inset from the first paint, a window right below it; the app MatOS in the dock', async () => {
    for (const inset of [0, 32]) {
      const { ctx, page: p } = await withInset(PHONE, inset);
      const look = () => p.evaluate(() => {
        const first = [...document.querySelectorAll('.os-page > [data-home-key]')].find(e => e.offsetParent);
        const matos = document.querySelector('.os-dock [data-dock-key="s:matos"]');
        return { bar: !!document.querySelector('.os-status').offsetParent, first: first ? first.getBoundingClientRect().top : null, matos: !!(matos && matos.offsetParent), firstInDock: (document.querySelector('[data-os-dock] > [data-dock-key]') || {}).getAttribute?.('data-dock-key') };
      });
      let l = await look();
      expectEqual([l.bar, l.matos, l.firstInDock], [false, true, 's:matos'], 'inset ' + inset + ', first paint: no status bar, MatOS first in the dock');
      expectTrue(l.first !== null && l.first >= inset + 8, 'inset ' + inset + ': the first thing is below the inset (' + Math.round(l.first) + ')');
      await p.locator('[data-os-dock] > [data-dock-key="s:store"]').tap();
      await p.waitForFunction(() => location.hash === '#/Store');
      // the window has grown out of its icon
      await p.waitForFunction(() => document.querySelector('.os-window.is-active').getAnimations({ subtree: true }).every(a => a.playState === 'finished'));
      const top = await p.evaluate(() => document.querySelector('.os-window.is-active').getBoundingClientRect().top);
      expectEqual(Math.round(top), inset, 'inset ' + inset + ': the window starts right below the inset');
      await closeWindow(p, true);
      l = await look();
      expectEqual([l.bar, l.matos], [false, true], 'inset ' + inset + ', closed again');
      await ctx.close();
    }
  });

  await check('the app MatOS on a phone: never removed (no minus, no Remove, dragged out of the dock it stays), opens the panel with the person, the notifications, the theme and the menus of MatOS and the account; Escape and Back close it, an entry opens its window', async () => {
    const { ctx, page: p } = await signedIn(PHONE);
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await p.reload({ waitUntil: 'networkidle' });
    const app = p.locator('[data-os-dock] > [data-dock-key="s:matos"]');
    // editing: every other icon of the dock has its minus, MatOS none
    await p.evaluate(() => document.querySelector('#os-brand-menu [data-os-do="edit"]').click());
    await p.waitForFunction(() => document.body.classList.contains('os-editing'));
    expectEqual(await p.evaluate(() => [document.querySelectorAll('[data-dock-key="s:matos"] > .os-remove').length, document.querySelectorAll('[data-os-dock] > [data-dock-key]:not([data-dock-key="s:matos"]) > .os-remove').length > 0]), [0, true], 'editing: no minus on MatOS');
    // dragged up out of the dock, it stays there
    const box = await app.boundingBox();
    await p.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await p.mouse.down();
    await p.mouse.move(box.x + box.width / 2, box.y - 30, { steps: 4 });
    await p.mouse.move(box.x + box.width / 2, box.y - 220, { steps: 10 });
    await p.mouse.up();
    await p.waitForTimeout(400);
    expectEqual(await p.evaluate(() => (document.querySelector('[data-os-dock] > [data-dock-key]') || {}).getAttribute?.('data-dock-key')), 's:matos', 'dragged out of the dock: it stays');
    await p.locator('[data-os-done]').click();
    await p.waitForFunction(() => !document.body.classList.contains('os-editing'));
    // its menu has no Remove
    await app.click({ button: 'right' });
    const menu = p.locator('.os-menu[role=menu]:not([id])');
    await menu.waitFor();
    const entries = await menu.locator('.os-menu__item').allTextContents();
    expectTrue(entries.some(t => /Open/.test(t)) && !entries.some(t => /Remove/.test(t)), 'its menu: Open, no Remove (' + entries.join(', ') + ')');
    await p.keyboard.press('Escape');
    // the panel
    await app.tap();
    const center = p.locator('#os-center');
    await center.waitFor({ state: 'visible' });
    const seen = await p.evaluate(() => {
      const c = document.getElementById('os-center');
      const text = sel => [...c.querySelectorAll(sel)].filter(e => e.offsetParent).map(e => e.textContent.replace(/\s+/g, ' ').trim());
      return { title: c.querySelector('h2').textContent, person: !!c.querySelector('.os-center__person'), tiles: text('.os-center__tile'), theme: text('[data-theme-set]'), labels: text('.os-menu__label'), items: text('.os-center__list .os-menu__item'), focus: document.activeElement && document.activeElement.closest('#os-center') !== null };
    });
    expectTrue(seen.person && seen.tiles.some(t => t.startsWith('Notifications')) && seen.focus, 'the panel: the person, the notifications, the focus in it');
    expectEqual(seen.theme, ['System', 'Light', 'Dark'], 'the panel: the theme');
    expectTrue(seen.labels.includes('Settings') && seen.labels.includes('Account') && !seen.labels.includes('Programs'), 'the panel: the settings and the account, no Programs (' + seen.labels.join(', ') + ')');
    for (const want of ['About MatOS', 'General', 'All apps', 'Edit the home screen', 'Look and wallpaper']) { expectTrue(seen.items.some(t => t.includes(want)), 'the panel has ' + want); }
    expectEqual(seen.items.filter(t => t.startsWith('Sign out')).length, 1, 'the panel: Sign out once');
    await p.keyboard.press('Escape');
    await center.waitFor({ state: 'hidden' });
    // Back closes it, and stays on the home screen
    await app.tap();
    await center.waitFor({ state: 'visible' });
    await p.goBack();
    await center.waitFor({ state: 'hidden' });
    expectEqual(new URL(p.url()).pathname, '/', 'Back: still the home screen');
    // the theme from the panel, kept by the account (put back afterwards)
    await app.tap();
    await center.waitFor({ state: 'visible' });
    const before = await p.evaluate(() => window.MatUi.theme.get());
    const other = before === 'dark' ? 'light' : 'dark';
    let saved = p.waitForResponse(r => r.url().endsWith('/api/theme'));
    await center.locator(`[data-theme-set="${other}"]`).tap();
    await saved;
    expectEqual(await p.evaluate(() => [document.documentElement.getAttribute('data-theme'), document.querySelector('#os-center [data-theme-set="' + document.documentElement.getAttribute('data-theme') + '"]').getAttribute('aria-pressed')]), [other, 'true'], 'the theme from the panel');
    saved = p.waitForResponse(r => r.url().endsWith('/api/theme'));
    await center.locator(`[data-theme-set="${before}"]`).tap();
    await saved;
    // its bell opens the notification center (js/os-notify.js) in its place
    await center.locator('.os-center__tile', { hasText: 'Notifications' }).tap();
    await p.locator('#os-notify').waitFor({ state: 'visible' });
    expectEqual(await center.isHidden(), true, 'the bell of the panel opens the notification center in its place');
    await p.keyboard.press('Escape');
    await p.locator('#os-notify').waitFor({ state: 'hidden' });
    // an entry opens its window and closes the panel (Activity: the test account is an administrator)
    await app.tap();
    await center.waitFor({ state: 'visible' });
    await center.locator('.os-center__tile[data-window="/Jobs"]').tap();
    await p.waitForFunction(() => location.hash === '#/Jobs');
    expectEqual(await center.isHidden(), true, 'an entry closes the panel');
    await closeWindow(p, true);
    await ctx.close();
  });

  await check('the theme changes in place: the status bar, the windows and the bar of the browser follow the button, the device and another tab, without a reload', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 1360, height: 900 }, colorScheme: 'light' });
    await p.goto(BASE + '/', { waitUntil: 'networkidle' });
    await p.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await p.reload({ waitUntil: 'networkidle' });
    const before = await p.evaluate(() => window.MatUi.theme.get());
    const look = () => p.evaluate(() => {
      const metas = [...document.querySelectorAll('meta[name="theme-color"]')];
      const frame = document.querySelector('.os-window.is-active iframe');
      return {
        theme: document.documentElement.getAttribute('data-theme') || 'system',
        button: (document.querySelector('#os-user-menu [data-theme-set][aria-pressed="true"]') || { getAttribute: () => null }).getAttribute('data-theme-set'),
        metas: metas.map(m => (m.getAttribute('media') ? m.getAttribute('media') + ' ' : '') + m.getAttribute('content')),
        bar: getComputedStyle(document.querySelector('.os-status')).color,
        frame: frame ? (frame.contentDocument.documentElement.getAttribute('data-theme') || 'system') : null,
        kept: window.__matosKept === 1,
      };
    });
    const cycleTo = async want => {
      if ((await look()).button !== want) {
        if (await p.isHidden('#os-user-menu')) { await p.click('.os-status [data-os-menu="os-user-menu"]'); }
        const saved = p.waitForResponse(r => r.url().endsWith('/api/theme'));
        await p.click('#os-user-menu [data-theme-set="' + want + '"]');
        await saved;
        await p.keyboard.press('Escape');
      }
      expectEqual((await look()).button, want, 'the theme in the menu of the person');
    };
    try {
      await cycleTo('system');
      await p.click('[data-os-dock] > [data-dock-key="s:store"]');
      await p.waitForFunction(() => location.hash === '#/Store');
      await p.waitForFunction(() => { const f = document.querySelector('.os-window.is-active iframe'); return f && f.contentDocument && f.contentDocument.readyState === 'complete'; });
      await p.evaluate(() => { window.__matosKept = 1; });
      let l = await look();
      expectEqual(l.metas, [CHROME_LIGHT], 'system on a light device: one theme-color, the light bar');
      const lightBar = l.bar;
      await cycleTo('light');
      l = await look();
      expectEqual([l.theme, l.frame, l.metas], ['light', 'light', [CHROME_LIGHT]], 'light');
      await cycleTo('dark');
      l = await look();
      expectEqual([l.theme, l.frame, l.metas], ['dark', 'dark', [CHROME_DARK]], 'dark');
      expectTrue(l.bar !== lightBar, 'dark: the status bar has the colours of the dark theme');
      await cycleTo('system');
      l = await look();
      expectEqual([l.theme, l.frame, l.metas, l.bar], ['system', 'system', [CHROME_LIGHT], lightBar], 'system again on a light device');
      // the device turns dark while the theme is System
      await p.emulateMedia({ colorScheme: 'dark' });
      await p.waitForFunction(dark => document.querySelector('meta[name="theme-color"]').getAttribute('content') === dark, CHROME_DARK);
      l = await look();
      expectTrue(l.bar !== lightBar, 'the device turned dark: the status bar follows');
      const wall = await p.evaluate(() => { const d = document.querySelector('.os-desktop'); return d.getAttribute('data-wallpaper') === 'orbit' ? getComputedStyle(d).getPropertyValue('--os-wall') : 'orbit-dark'; });
      expectTrue(wall.includes('orbit-dark'), 'the device turned dark: Orbit has its dark picture (' + wall + ')');
      expectEqual(await p.evaluate(() => document.querySelector('.os-window.is-active iframe').contentWindow.matchMedia('(prefers-color-scheme: dark)').matches), true, 'the window follows the device too');
      await p.emulateMedia({ colorScheme: 'light' });
      await p.waitForFunction(light => document.querySelector('meta[name="theme-color"]').getAttribute('content') === light, CHROME_LIGHT);
      // another tab of this browser chooses Dark (the installed app beside a tab): the home screen follows without a reload
      const other = await ctx.newPage();
      await other.goto(BASE + '/Apps', { waitUntil: 'domcontentloaded' });
      await other.evaluate(() => window.MatUi.theme.set('dark'));
      await p.waitForFunction(() => document.documentElement.getAttribute('data-theme') === 'dark');
      l = await look();
      expectEqual([l.theme, l.button, l.frame, l.metas, l.kept], ['dark', 'dark', 'dark', [CHROME_DARK], true], 'another tab chose Dark');
      await other.evaluate(() => window.MatUi.theme.set('system'));
      await p.waitForFunction(() => !document.documentElement.hasAttribute('data-theme'));
      await other.close();
      expectEqual((await look()).kept, true, 'the home screen never reloaded');
    } finally {
      await cycleTo(before).catch(() => {});
      await ctx.close();
    }
    // on a phone the window fills the screen: the bar of the browser takes its colour, and the bar's colour again once it is closed
    const ph = await signedIn({ ...PHONE, colorScheme: 'dark' });
    await ph.page.goto(BASE + '/', { waitUntil: 'networkidle' });
    const meta = () => ph.page.evaluate(() => [...document.querySelectorAll('meta[name="theme-color"]')].map(m => m.getAttribute('content')));
    if (before === 'system') { expectEqual(await meta(), [CHROME_DARK], 'phone, a dark device: the dark bar'); }
    await ph.page.locator('[data-os-dock] > [data-dock-key="s:store"]').tap();
    await ph.page.waitForFunction(() => location.hash === '#/Store');
    const windowBg = await ph.page.evaluate(() => getComputedStyle(document.body).getPropertyValue('--os-bar-solid').trim());
    expectEqual(await meta(), [windowBg], 'phone, a window open: the colour of the bar of the window');
    await closeWindow(ph.page, true);
    expectEqual((await meta()).length, 1, 'phone, closed: one theme-color');
    expectTrue((await meta())[0] !== windowBg, 'phone, closed: the colour of the bar again');
    await ph.ctx.close();
  });

  // The strip under the device's own bar (iOS draws its clock over an installed app): every pixel of it the colour of the title bar, never the wallpaper,
  // the glass of the status bar or the blur of something open over the home screen (the owner's report of 2026-12-03: no background, sometimes blurred).
  await check('installed as an app: the strip under the device\'s bar is solid in the colour of the title bar, with nothing open, a folder, All apps, the panel MatOS and a window; light and dark, phone and a larger screen', async () => {
    const INSET = 32;
    // the pixels of the strip, read in the page from a screenshot of it: their colours (as #rrggbb) and how many differ from the first
    const strip = async (p, what) => {
      const png = await p.screenshot({ clip: { x: 0, y: 0, width: p.viewportSize().width, height: INSET } });
      return p.evaluate(async b64 => {
        const img = new Image();
        img.src = 'data:image/png;base64,' + b64;
        await img.decode();
        const c = document.createElement('canvas');
        c.width = img.naturalWidth; c.height = img.naturalHeight;
        const g = c.getContext('2d');
        g.drawImage(img, 0, 0);
        const d = g.getImageData(0, 0, c.width, c.height).data;
        const hex = i => '#' + [d[i], d[i + 1], d[i + 2]].map(v => v.toString(16).padStart(2, '0')).join('');
        const seen = new Set();
        for (let i = 0; i < d.length; i += 4) { seen.add(hex(i)); }
        return [...seen];
      }, png.toString('base64'));
    };
    const chrome = p => p.evaluate(() => {
      const c = getComputedStyle(document.body).getPropertyValue('--os-chrome').trim();
      const e = document.createElement('i'); e.style.color = c; document.body.appendChild(e);
      const rgb = getComputedStyle(e).color.match(/\d+/g).map(Number); e.remove();
      return '#' + rgb.slice(0, 3).map(v => v.toString(16).padStart(2, '0')).join('');
    });
    const solid = async (p, what) => {
      const colours = await strip(p, what);
      const want = await chrome(p);
      expectEqual(colours, [want], what + ': the strip is one colour, the title bar\'s');
    };
    for (const [label, options] of [['phone', PHONE], ['larger screen', { viewport: { width: 1360, height: 900 } }]]) {
      for (const theme of ['light', 'dark']) {
        const { ctx, page: p } = await withInset(options, INSET);
        await p.evaluate(t => document.documentElement.setAttribute('data-theme', t), theme);
        await p.waitForTimeout(400);
        const what = label + ', ' + theme;
        await solid(p, what + ', nothing open');
        await p.evaluate(() => document.querySelector('.os-folderbtn').click());
        await p.waitForSelector('.os-folder:not([hidden])');
        await p.waitForTimeout(450);
        await solid(p, what + ', a folder open');
        await p.keyboard.press('Escape');
        await p.waitForFunction(() => ![...document.querySelectorAll('.os-folder')].some(f => !f.hidden));
        await p.evaluate(() => document.querySelector('[data-os-drawer-open]').click());
        await p.waitForSelector('#os-drawer:not([hidden])');
        await p.waitForTimeout(450);
        await solid(p, what + ', All apps open');
        await p.keyboard.press('Escape');
        await p.waitForFunction(() => document.getElementById('os-drawer').hidden);
        if (label === 'phone') {
          await p.evaluate(() => document.querySelector('[data-os-dock] [data-os-center]').click());
          await p.waitForSelector('#os-center:not([hidden])');
          await p.waitForTimeout(450);
          await solid(p, what + ', the panel MatOS open');
          await p.keyboard.press('Escape');
          await p.waitForFunction(() => document.getElementById('os-center').hidden);
          await p.locator('[data-os-dock] > [data-dock-key="s:store"]').tap();
          await p.waitForFunction(() => location.hash === '#/Store');
          await p.waitForTimeout(450);
          const windowBg = await p.evaluate(() => getComputedStyle(document.body).getPropertyValue('--os-window-bg').trim());
          expectTrue(windowBg.length > 0, what + ': the window has a colour');
          await solid(p, what + ', a window open');
          expectEqual(await chrome(p), await p.evaluate(() => { const e = document.querySelector('.os-window.is-active .os-window__bar'); const rgb = getComputedStyle(e).backgroundColor.match(/\d+/g).map(Number); return '#' + rgb.slice(0, 3).map(v => v.toString(16).padStart(2, '0')).join(''); }), what + ': the strip is the colour of the window\'s bar');
          await closeWindow(p, true);
        } else {
          // a window that fills the screen: the strip, the status bar and the window's bar read as one bar (no glass over the wallpaper)
          await p.evaluate(() => document.querySelector('[data-os-dock] > [data-dock-key="s:store"]').click());
          await p.waitForFunction(() => location.hash === '#/Store');
          await p.click('.os-window.is-active [data-win-max]');
          await p.waitForFunction(() => document.body.classList.contains('os-taskbar'));
          await p.waitForTimeout(500);
          await solid(p, what + ', a window filling the screen');
          const look = await p.evaluate(() => {
            const hex = c => '#' + c.match(/\d+/g).map(Number).slice(0, 3).map(v => v.toString(16).padStart(2, '0')).join('');
            const bar = getComputedStyle(document.querySelector('.os-status'));
            return { status: hex(bar.backgroundColor), blur: bar.backdropFilter, window: hex(getComputedStyle(document.querySelector('.os-window.is-active .os-window__bar')).backgroundColor), meta: document.querySelector('meta[name="theme-color"]').getAttribute('content') };
          });
          const want = await chrome(p);
          expectEqual([look.status, look.window, look.blur], [want, want, 'none'], what + ', a window filling the screen: the status bar solid in the colour of the window\'s bar');
          expectEqual(look.meta.toLowerCase(), want, what + ', a window filling the screen: the bar of the browser in that colour');
          await closeWindow(p, false);
          await p.waitForFunction(() => !document.body.classList.contains('os-taskbar'));
          await p.waitForTimeout(400);
          await solid(p, what + ', the window closed again');
        }
        await ctx.close();
      }
    }
  });
}

// The look Retro (docs/ARCHITECTURE.md "The looks"): saved in the window of the account, the home screen changes in place; the account is put back.
async function homeModern(signedIn) {
  await check('the look Modern: chosen in its window it changes the home screen in place (a taskbar with its icons in the middle, the Start menu, the menu of MatOS behind it) and back', async () => {
    const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
    const noWindows = () => page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
    const save = async (id) => {
      await page.goto('about:blank');
      await page.goto(BASE + '/#/Account/Profile?tab=home');
      const f = page.frameLocator('.os-window.is-active .os-window__frame');
      await f.locator('form[data-os-look-saved]').waitFor();
      await page.waitForFunction(() => { const w = document.querySelector('.os-window.is-active'); return w && !w.matches('.is-loading, .is-opening'); });
      await page.evaluate(() => { window.mvNoReload = true; });
      await f.locator(`input[name=look][value=${id}]`).check({ force: true });
      await f.locator('form[data-os-look-saved] button[type=submit]').click();
      await page.waitForFunction(look => (document.documentElement.getAttribute('data-os-look') || 'matos') === look, id, { timeout: 10000 });
      expectTrue(await page.evaluate(() => window.mvNoReload === true), 'the home screen did not reload');
    };
    const wall = () => page.getAttribute('.os-desktop', 'data-wallpaper');
    const before = await wall();
    try {
      await save('modern');
      await page.waitForFunction(() => document.querySelector('.os-desktop').getAttribute('data-wallpaper') === 'silk', null, { timeout: 10000 });
      const shape = await page.evaluate(() => {
        const r = s => document.querySelector(s).getBoundingClientRect();
        const icons = Array.from(document.querySelectorAll('.os-dock__all, .os-dock__app')).map(e => e.getBoundingClientRect()).filter(b => b.width);
        return { bar: Math.round(r('.os-dock').bottom), width: Math.round(r('.os-dock').width), h: window.innerHeight, w: window.innerWidth, middle: (icons[0].left + icons[icons.length - 1].right) / 2,
          clock: r('.os-status__clock').top, brand: r('.os-status__brand').width, frame: document.querySelector('.os-window.is-active iframe').contentDocument.documentElement.getAttribute('data-os-look') };
      });
      expectEqual(shape.bar, shape.h, 'the bar is at the bottom edge');
      expectEqual(shape.width, shape.w, 'as wide as the screen');
      expectTrue(Math.abs(shape.middle - shape.w / 2) <= 4, 'its icons are in the middle: ' + shape.middle);
      expectTrue(shape.clock > shape.h - 60, 'the clock is in it');
      expectEqual(shape.brand, 0, 'the button of the status bar is not there');
      expectEqual(shape.frame, 'modern', 'the page in the window has the look');
      await page.click('.os-window.is-active .os-lights [data-win-max]');
      await page.waitForFunction(() => { const w = document.querySelector('.os-window.is-active').getBoundingClientRect(), d = document.querySelector('.os-dock').getBoundingClientRect(); return w.top === 0 && Math.abs(w.bottom - d.top) <= 1; }, null, { timeout: 5000 });
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await noWindows();
      // the Start button opens the Start menu and closes it
      await page.click('[data-os-drawer-open]');
      await page.waitForFunction(() => { const s = document.querySelector('.os-drawer__sheet').getBoundingClientRect(), d = document.querySelector('.os-dock').getBoundingClientRect(); return s.width > 0 && s.width < 700 && s.bottom <= d.top && d.top - s.bottom < 30; }, null, { timeout: 5000 });
      await page.click('[data-os-drawer-open]');
      await page.waitForFunction(() => document.querySelector('.os-drawer').hidden, null, { timeout: 5000 });
      // the menu of MatOS: the button in its foot, a right click on the Start button
      await page.click('[data-os-drawer-open]');
      await page.click('.os-drawer__more');
      await page.locator('#os-brand-menu').waitFor();
      expectTrue(!(await page.isVisible('.os-drawer')), 'the menu takes the place of the Start menu');
      await page.keyboard.press('Escape');
      await page.click('[data-os-drawer-open]', { button: 'right' });
      await page.locator('#os-brand-menu').waitFor();
      await page.keyboard.press('Escape');
      expectTrue(!(await page.isVisible('#os-brand-menu')), 'Escape closes it');
      expectEqual(await page.getAttribute('[data-os-drawer-open]', 'aria-expanded'), 'false', 'and the Start button is not pressed any more');
      // the keys reach the foot of the Start menu; a click on the empty bar closes it, and so does a menu of the tray
      await page.click('[data-os-drawer-open]');
      const stops = [];
      for (let i = 0; i < 4; i++) { stops.push(await page.evaluate(() => { const a = document.activeElement; return a.matches('[data-os-drawer-find]') ? 'find' : a.closest('.os-drawer__grid') ? 'app' : a.className; })); await page.keyboard.press('Tab'); }
      expectEqual(stops.join(), 'find,app,os-drawer__me,os-drawer__more', 'Tab goes through the Start menu');
      await page.mouse.click(60, 880);
      await page.waitForFunction(() => document.querySelector('.os-drawer').hidden, null, { timeout: 5000 });
      await page.click('[data-os-drawer-open]');
      await page.click('.os-status [data-os-menu="os-user-menu"]');
      expectTrue(await page.isVisible('#os-user-menu') && !(await page.isVisible('.os-drawer')), 'the menu of the person in place of the Start menu');
      await page.keyboard.press('Escape');
      // an app dragged out of the Start menu is under the pointer, once the menu stands still (Escape takes the drag back)
      await page.click('[data-os-drawer-open]');
      await page.waitForFunction(() => !document.querySelector('.os-drawer').getAnimations({ subtree: true }).some(a => a.playState === 'running'));
      const app = await page.locator('.os-drawer__grid > .os-app:visible').first().boundingBox();
      await page.mouse.move(app.x + app.width / 2, app.y + 20);
      await page.mouse.down();
      await page.mouse.move(app.x + app.width / 2 + 30, app.y + 60, { steps: 5 });
      await page.mouse.move(300, 600, { steps: 8 });
      const ghost = await page.evaluate(() => { const g = document.querySelector('.os-ghost').getBoundingClientRect(); return 300 >= g.left - 4 && 300 <= g.right + 4 && 600 >= g.top - 4 && 600 <= g.bottom + 4; });
      await page.keyboard.press('Escape');
      await page.mouse.up();
      expectTrue(ghost, 'its picture is under the pointer');
      // an app out of the Start menu, found by its name
      await page.click('[data-os-drawer-open]');
      await page.keyboard.type('Settings');
      await page.keyboard.press('Enter');
      await page.locator('.os-window.is-active .os-window__menus [data-os-bar]').first().waitFor();
      expectEqual(await page.locator('.os-dock .is-front').count(), 1, 'its icon in the bar is marked');
      // its icon beside the open Start menu puts the window away and closes the menu
      await page.click('[data-os-drawer-open]');
      await page.click('.os-dock .is-front');
      await page.waitForFunction(() => document.querySelector('.os-drawer').hidden && !document.querySelector('.os-window:not([hidden])'), null, { timeout: 5000 });
      await page.click('.os-dock .is-running');
      await page.locator('.os-window.is-active').waitFor();
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await noWindows();
      // a phone keeps the shape of every look
      await page.setViewportSize({ width: 390, height: 844 });
      await page.waitForFunction(() => { const d = document.querySelector('.os-dock').getBoundingClientRect(); return d.left > 0 && d.bottom < window.innerHeight; }, null, { timeout: 5000 });
    } finally {
      await page.setViewportSize({ width: 1360, height: 900 });
      await save('matos');
    }
    await page.waitForFunction(w => document.querySelector('.os-desktop').getAttribute('data-wallpaper') === w, before, { timeout: 10000 });
    await ctx.close();
  });
}

async function homeRetro(signedIn) {
  await check('the look Retro: chosen in its window it changes the home screen in place (taskbar, Start, Programs, menus in the window, its own wallpaper) and back', async () => {
    const { ctx, page } = await signedIn({ viewport: { width: 1360, height: 900 } });
    const noWindows = () => page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
    const save = async (id) => {
      await page.goto('about:blank');
      await page.goto(BASE + '/#/Account/Profile?tab=home');
      const f = page.frameLocator('.os-window.is-active .os-window__frame');
      await f.locator('form[data-os-look-saved]').waitFor();
      await page.waitForFunction(() => { const w = document.querySelector('.os-window.is-active'); return w && !w.matches('.is-loading, .is-opening'); });
      await page.evaluate(() => { window.mvNoReload = true; });
      await f.locator(`input[name=look][value=${id}]`).check({ force: true });
      await f.locator('form[data-os-look-saved] button[type=submit]').click();
      await page.waitForFunction(look => (document.documentElement.getAttribute('data-os-look') || 'matos') === look, id, { timeout: 10000 });
      expectTrue(await page.evaluate(() => window.mvNoReload === true), 'the home screen did not reload');
    };
    const wall = () => page.getAttribute('.os-desktop', 'data-wallpaper');
    const before = await wall();
    try {
      await save('retro');
      await page.waitForFunction(() => document.querySelector('.os-desktop').getAttribute('data-wallpaper') === 'teal', null, { timeout: 10000 });
      const shape = await page.evaluate(() => {
        const r = s => document.querySelector(s).getBoundingClientRect();
        return { bar: Math.round(r('.os-dock').bottom), width: Math.round(r('.os-dock').width), start: Math.round(r('.os-status__brand').top), words: document.querySelector('.os-status__brand').innerText.trim(),
          entries: Array.from(document.querySelectorAll('.os-dock__win')).map(e => e.getAttribute('data-title')), h: window.innerHeight, w: window.innerWidth, frame: document.querySelector('.os-window.is-active iframe').contentDocument.documentElement.getAttribute('data-os-look') };
      });
      expectEqual(shape.bar, shape.h, 'the bar is at the bottom edge');
      expectEqual(shape.width, shape.w, 'as wide as the screen');
      expectTrue(shape.start > shape.h - 60, 'the Start button is in it');
      expectEqual(shape.words, 'Start', 'its word');
      expectEqual(shape.entries.join(), 'Account', 'the window has its button');
      expectEqual(shape.frame, 'retro', 'the page in the window has the look');
      // a window as it opens stands free and follows its bar
      const place = () => page.evaluate(() => { const r = document.querySelector('.os-window.is-active').getBoundingClientRect(); return [r.x, r.y, r.width, r.height].map(Math.round); });
      const at = await place();
      const grip = await page.locator('.os-window.is-active .os-window__title').boundingBox();
      await page.mouse.move(grip.x + 200, grip.y + 8);
      await page.mouse.down();
      await page.mouse.move(grip.x + 100, grip.y + 108, { steps: 10 });
      await page.mouse.up();
      // (the first pixels only start the drag)
      const to = await place();
      expectTrue(at[0] - to[0] >= 80 && at[0] - to[0] <= 100 && to[1] - at[1] >= 80 && to[1] - at[1] <= 100, 'the window moved with its bar: ' + at + ' to ' + to);
      expectEqual(to.slice(2).join(), at.slice(2).join(), 'its size stayed');
      await page.click('.os-window.is-active .os-lights [data-win-max]');
      await page.waitForFunction(() => { const w = document.querySelector('.os-window.is-active').getBoundingClientRect(), d = document.querySelector('.os-dock').getBoundingClientRect(); return w.top === 0 && Math.abs(w.bottom - d.top) <= 1; }, null, { timeout: 5000 });
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await noWindows();
      await page.click('.os-status__brand');
      await page.click('[data-os-sub="os-programs-menu"]');
      await page.locator('#os-programs-menu .os-menu__item', { hasText: 'Settings' }).click();
      await page.locator('.os-window.is-active .os-window__menus [data-os-bar]').first().waitFor();
      await page.locator('.os-window.is-active .os-window__menus [data-os-bar]').nth(1).click();
      expectEqual(await page.locator('.os-menu:visible').count(), 1, 'a menu of the page opens in its window');
      await page.keyboard.press('Escape');
      await page.click('.os-window.is-active .os-lights [data-win-close]');
      await noWindows();
      // a phone keeps the shape of every look
      await page.setViewportSize({ width: 390, height: 844 });
      await page.waitForFunction(() => { const d = document.querySelector('.os-dock').getBoundingClientRect(); return d.left > 0 && d.bottom < window.innerHeight; }, null, { timeout: 5000 });
      expectTrue(!(await page.locator('.os-status__brand').isVisible()), 'no Start button on a phone');
    } finally {
      await page.setViewportSize({ width: 1360, height: 900 });
      await save('matos');
    }
    await page.waitForFunction(id => document.querySelector('.os-desktop').getAttribute('data-wallpaper') === id, before, { timeout: 10000 });
    expectTrue(!(await page.locator('.os-status__start').isVisible()), 'no word Start in the look of MatOS');
    await ctx.close();
  });
}

// The menus of the window in front in the status bar, like the menu bar of a Mac (MatDesign docs/PLATFORM.md "The menus of the window in front"): the settings
// declare theirs (<template data-app-menu>); in front, they stand beside the logo; View checks the part shown and opens another in the window; a command runs in
// the page (Save, offered once the form changed: its send is caught here, nothing is saved); the keys; the desktop in front has none; on a phone the window's
// menu button opens them as one list.
async function homeAppMenus(page, signedIn) {
  const bar = () => page.locator('[data-os-appmenu]:not([hidden]) [data-os-bar]');
  const labels = () => bar().evaluateAll(els => els.map(e => e.textContent));
  const barMenu = page.locator('#os-bar-menu');
  const focused = () => page.evaluate(() => (document.activeElement && document.activeElement.textContent || '').trim());
  const settingsFrame = path => page.frames().find(f => { try { return new URL(f.url()).pathname === path; } catch (e) { return false; } });

  await check('the menus of the window in front stand in the status bar: View checks the part shown and opens another, a command runs in the page, the keys, none for the desktop', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await page.reload({ waitUntil: 'networkidle' });
    expectEqual(await bar().count(), 0, 'no menus without a window');

    await page.click('.os-status__brand');
    await page.hover('#os-brand-menu [data-os-sub="os-settings-menu"]');
    await page.locator('#os-settings-menu').waitFor({ state: 'visible' });
    await page.locator('#os-settings-menu [data-window="/Settings"]').click();
    await page.waitForFunction(() => document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]').length > 0, null, { timeout: 15000 });
    expectEqual(await labels(), ['Settings', 'File', 'View', 'Help'], 'the menus of General');
    expectTrue(await bar().first().evaluate(b => b.classList.contains('os-appmenu__btn--app')), 'the first one, the app\'s own, in bold');
    expectTrue(await page.locator('[data-os-active]').isHidden(), 'in place of the name of the window');

    // View: the part shown is checked; another one opens in the window
    await bar().filter({ hasText: 'View' }).click();
    expectTrue(await barMenu.isVisible(), 'View opens under its name');
    expectEqual(await barMenu.locator('[aria-checked="true"]').innerText(), 'General', 'View checks General');
    expectEqual(await barMenu.locator('[role=menuitemcheckbox]').count(), 9, 'the nine parts of the settings (General, Address, Engines, Nodes, Networks, Store, Updates, System, Logs)');
    await barMenu.locator('.os-menu__item', { hasText: 'Address' }).click();
    await page.waitForFunction(() => location.hash === '#/Settings/Address');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]')].map(b => b.textContent).join() === 'Settings,View,Help', null, { timeout: 15000 });
    await bar().filter({ hasText: 'View' }).click();
    expectEqual(await barMenu.locator('[aria-checked="true"]').innerText(), 'Address', 'now View checks Address');

    // the keys: Escape gives the focus back to the name of the menu; the arrows open, go down and go to the menu beside
    await page.keyboard.press('Escape');
    expectTrue(!(await barMenu.isVisible()), 'Escape closes it');
    expectEqual(await focused(), 'View', 'and the focus is back on View');
    await page.keyboard.press('ArrowLeft');
    expectEqual(await focused(), 'Settings', 'the left arrow goes to the menu beside');
    await page.keyboard.press('ArrowDown');
    expectTrue(await barMenu.isVisible(), 'the down arrow opens it');
    expectEqual(await focused(), 'About MatOS', 'on its first entry');
    await page.keyboard.press('ArrowDown');
    expectEqual(await focused(), 'Check for updates…', 'the down arrow goes down; a line is passed over');
    await page.keyboard.press('ArrowRight');
    expectEqual(await focused(), 'General', 'the right arrow opens View, the next menu');
    await page.keyboard.press('Escape');

    // a command of the page: Save is offered once the form changed, and runs in the page (its send is caught: nothing is saved)
    await bar().filter({ hasText: 'View' }).click();
    await barMenu.locator('.os-menu__item', { hasText: 'General' }).click();
    await page.waitForFunction(() => location.hash === '#/Settings');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]')].map(b => b.textContent).join() === 'Settings,File,View,Help', null, { timeout: 15000 });
    const frame = settingsFrame('/Settings');
    expectTrue(!!frame, 'the frame of General');
    await bar().filter({ hasText: 'File' }).click();
    expectEqual(await barMenu.locator('.os-menu__item', { hasText: 'Save' }).getAttribute('aria-disabled'), 'true', 'Save waits for a change');
    await page.keyboard.press('Escape');
    await frame.evaluate(() => {
      window.e2eHeard = [];
      document.addEventListener('mat:app-command', e => window.e2eHeard.push(e.detail.command));
      window.addEventListener('submit', e => { e.preventDefault(); e.stopImmediatePropagation(); window.e2eHeard.push('submit'); }, true);
    });
    const name = frame.locator('#Input_InstanceName');
    await name.fill(await name.inputValue());
    await page.waitForFunction(() => {
      const b = [...document.querySelectorAll('[data-os-bar]')].find(x => x.textContent === 'File');
      return !!b;
    });
    await bar().filter({ hasText: 'File' }).click();
    await page.waitForFunction(() => { const s = [...document.querySelectorAll('#os-bar-menu .os-menu__item')].find(i => i.textContent.trim() === 'Save'); return s && s.getAttribute('aria-disabled') !== 'true'; }, null, { timeout: 5000 });
    await barMenu.locator('.os-menu__item', { hasText: 'Save' }).click();
    await frame.waitForFunction(() => window.e2eHeard.length >= 2, null, { timeout: 5000 });
    expectEqual(await frame.evaluate(() => window.e2eHeard), ['save', 'submit'], 'the page heard the command and its button sent the form');

    // the desktop in front: no menus; the window back in front: its menus again
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="desktop"]');
    await page.waitForFunction(() => document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]').length === 0);
    expectTrue(await page.locator('[data-os-appmenu]').isHidden(), 'the desktop in front has no menus');
    // the window's own thing in the dock: Settings kept there when it opens /Settings, else the icon of the window (with an update waiting, Settings in the
    // dock leads to /Settings/Updates, another window)
    await page.locator('.os-dock [data-win-id][data-title="Settings"], .os-dock [data-window="/Settings"]').first().click();
    await page.waitForFunction(() => document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]').length === 4);
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
    expectEqual(await bar().count(), 0, 'no menus once the windows are closed');
  });

  await check('phone: no menus in the status bar; the menu button of the window opens them as one list, and an entry opens its part', async () => {
    const { ctx, page: p } = await signedIn({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    await p.goto(BASE + '/#/Settings/Nodes', { waitUntil: 'networkidle' });
    const btn = p.locator('.os-window.is-active [data-win-menu]');
    await btn.waitFor({ state: 'visible', timeout: 15000 });
    expectTrue(await p.locator('[data-os-appmenu]').isHidden(), 'no menus in the status bar of a phone');
    await btn.tap();
    const list = p.locator('#os-bar-menu');
    expectTrue(await list.isVisible(), 'the menu button opens the list');
    const heads = await list.locator('.os-menu__label').allInnerTexts();
    expectEqual(heads.map(h => h.toLowerCase()), ['settings', 'node', 'view', 'help'], 'each menu under its name');
    const box = await list.boundingBox();
    expectTrue(box.x >= 0 && box.x + box.width <= 390, 'the list fits the phone');
    await list.locator('.os-menu__item', { hasText: 'System' }).tap();
    await p.waitForFunction(() => location.hash === '#/Settings/System');
    await ctx.close();
  });

  // An installed app of another origin (MATOS_E2E_MENU_APP=<id of the app in MatOS>, an app whose pages declare menus, MatDrive): its window is Pages/Apps/Open, which
  // frames the app and passes its menus on (js/window-mode.js). Needs the app signed in inside the frame: run against an address of the same site as the app
  // (http://<host>:8030 when the app is http://<host>:<port>) with MATOS_SSO=1.
  const appId = process.env.MATOS_E2E_MENU_APP;
  if (!appId) {
    return;
  }

  await check('an installed app gives its menus to the status bar through its window: the first one its own, a link opens in the window, none for the desktop', async () => {
    await page.goto(BASE + '/', { waitUntil: 'networkidle' });
    await page.evaluate(() => sessionStorage.removeItem('matos.os.windows'));
    await page.goto(BASE + '/#/Apps/Open?id=' + appId, { waitUntil: 'networkidle' });
    await page.waitForFunction(() => document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]').length > 0, null, { timeout: 30000 });
    const names = await bar().evaluateAll(els => els.map(e => e.textContent));
    expectTrue(!names.includes('View') && !names.includes('Help'), 'the menus of the app, not of the settings: ' + names.join(', '));
    expectTrue(await bar().first().evaluate(b => b.classList.contains('os-appmenu__btn--app')), 'the first one, the app\'s own, in bold');
    const appFrame = () => page.frames().find(f => { try { return new URL(f.url()).origin !== new URL(BASE).origin; } catch (e) { return false; } });
    expectTrue(!!appFrame(), 'the app is in a frame of its own origin');

    // the first link of the last menu (Go): the window opens it, as the app at that path
    await bar().last().click();
    const links = await barMenu.locator('.os-menu__item').evaluateAll(els => els.map(e => e.textContent.trim()));
    expectTrue(links.length > 1, 'the menu has entries: ' + links.join(', '));
    const target = links[1];
    await barMenu.locator('.os-menu__item', { hasText: target }).first().click();
    await page.waitForFunction(() => /^#\/Apps\/Open\?id=\d+&path=/.test(location.hash), null, { timeout: 15000 });
    const path = decodeURIComponent(await page.evaluate(() => location.hash.replace(/^.*&path=/, '')));
    for (let i = 0; i < 60 && !(appFrame() && new URL(appFrame().url()).pathname === path.split('?')[0]); i++) { await page.waitForTimeout(250); }
    expectEqual(appFrame() && new URL(appFrame().url()).pathname, path.split('?')[0], 'the app shows ' + target);
    await page.waitForFunction(() => document.querySelectorAll('[data-os-appmenu]:not([hidden]) [data-os-bar]').length > 0, null, { timeout: 30000 });

    // the desktop in front: no menus
    await page.click('.os-status__brand');
    await page.click('#os-brand-menu [data-os-do="close-all"]');
    await page.waitForFunction(() => document.querySelectorAll('.os-window').length === 0);
    expectEqual(await bar().count(), 0, 'no menus once the window is closed');
  });
}

async function cloud(browser, page) {
  const port = Number(process.env.MATOS_E2E_CLOUD_PORT || 0);
  if (!port) {
    console.log('  skip  MATOS_E2E_CLOUD_PORT is not set: the sign-in with the Mattiverse account is not checked');
    return;
  }

  const { startService, mailFor } = require('./service-run');
  const service = await startService({ listen: '0.0.0.0', port });
  const email = `e2e-matos-${Date.now().toString(36)}@example.com`;
  const password = 'a long password of the browser checks';
  const name = 'e2e' + Math.random().toString(36).slice(2, 9);
  const portal = await browser.newContext({ viewport: { width: 1360, height: 900 } });
  const cloudPage = await portal.newPage();
  try {
    await check('cloud: an account of the Mattiverse Cloud is made and confirmed by its mail', async () => {
      const since = Date.now() - 1000;
      await cloudPage.goto(service.base + '/account/signup');
      await cloudPage.fill('#Input_Email', email);
      await cloudPage.fill('#Input_Password', password);
      await cloudPage.fill('#Input_ConfirmPassword', password);
      await Promise.all([cloudPage.waitForLoadState('networkidle'), cloudPage.click('button[type=submit]')]);
      const link = (await mailFor(service.mail, email, 'Confirm your Mattiverse account', since)).match(/https?:\/\/\S+\/account\/confirm\?token=[A-Za-z0-9_-]+/)[0];
      await cloudPage.goto(link);
      await Promise.all([cloudPage.waitForLoadState('networkidle'), cloudPage.click('button[type=submit]')]);
      await cloudPage.goto(service.base + '/account/signin');
      await cloudPage.fill('#Input_Email', email);
      await cloudPage.fill('#Input_Password', password);
      await Promise.all([cloudPage.waitForURL(u => u.pathname === '/account'), cloudPage.click('button[type=submit]')]);
    });

    await check('cloud: Settings, Address asks for the account first and shows no name field without it', async () => {
      await page.goto(BASE + '/Settings/Address');
      expectTrue(await page.locator('[data-cloud-link-start]').isVisible(), 'the button Sign in with your Mattiverse account');
      expectTrue((await page.locator('a[href$="/account/signup"]').getAttribute('href')).startsWith('http://host.docker.internal:' + port), 'Create one leads to the sign-up of the cloud');
      expectEqual(await page.locator('form[action*="handler=Register"]').count(), 0, 'no name without the account');
    });

    await check('cloud: MatOS shows a code, the portal confirms it, MatOS is linked (it never sees the password)', async () => {
      await page.click('[data-cloud-link-start]');
      await page.waitForFunction(() => /^[A-Z]{4}-[A-Z]{4}$/.test((document.querySelector('[data-cloud-link-code]') || {}).textContent || ''), null, { timeout: 15000 });
      const code = await page.locator('[data-cloud-link-code]').innerText();
      const open = await page.locator('[data-cloud-link-open]').getAttribute('href');
      expectTrue(open.endsWith('/link?code=' + code), 'the button opens the cloud with the code: ' + open);
      // the browser of the person reaches the cloud at 127.0.0.1; MatOS named it as it reaches it
      await cloudPage.goto(open.replace(/^https?:\/\/[^/]+/, service.base));
      expectTrue((await cloudPage.locator('dl').innerText()).includes(code), 'the portal shows the same code');
      await Promise.all([cloudPage.waitForLoadState('networkidle'), cloudPage.click('button[type=submit]:not([formnovalidate])')]);
      expectTrue((await cloudPage.locator('.mat-alert--success').innerText()).includes('is linked to your account'), 'approved');
      await page.waitForFunction(() => /Linked/.test(document.querySelector('[data-cloud-link]').textContent), null, { timeout: 30000 });
      expectTrue((await page.locator('[data-cloud-link]').innerText()).includes(email), 'MatOS names the account');
    });

    await check('cloud: a free address of the account is used for the apps, and the portal lists the MatOS and the address', async () => {
      await page.goto(BASE + '/Settings/Address');
      await page.fill('#Name', name);
      await Promise.all([page.waitForURL(u => u.pathname.startsWith('/Jobs/Details')), page.click('form[action*="handler=Register"] button[type=submit]')]);
      await jobEnds(page).catch(() => { /* the engines of a test MatOS may be missing: the address is registered before the job */ });
      await cloudPage.goto(service.base + '/account');
      expectTrue((await cloudPage.locator('table').innerText()).includes(name + '.my.mattiverse.de'), 'the portal lists the MatOS with its address');
      await cloudPage.goto(service.base + '/account/addresses');
      expectTrue((await cloudPage.locator('table').innerText()).includes(name + '.my.mattiverse.de'), 'and the address');
    });

    await check('cloud: unlinking ends the link in MatOS and in the portal; the address stays in the account', async () => {
      await page.goto(BASE + '/Settings/Address');
      await page.click('[data-cloud-link] button[form="cloud-unlink"]');
      await Promise.all([page.waitForURL(u => u.pathname.startsWith('/Jobs/Details')), page.locator('dialog[open] button[value=ok]').click()]);
      await jobEnds(page).catch(() => { /* ConnectEngines of a test MatOS without engines */ });
      await page.goto(BASE + '/Settings/Address');
      expectTrue(await page.locator('[data-cloud-link-start]').isVisible(), 'MatOS offers the sign-in again');
      await cloudPage.goto(service.base + '/account');
      expectTrue((await cloudPage.locator('main').innerText()).includes('No MatOS linked yet'), 'the portal lists no MatOS');
      await cloudPage.goto(service.base + '/account/addresses');
      expectTrue((await cloudPage.locator('table').innerText()).includes('No MatOS'), 'the address is assigned to none');
    });

    await check('cloud: deleting the account gives its address back', async () => {
      await cloudPage.goto(service.base + '/account/settings?tab=delete');
      await cloudPage.fill('#Current', password);
      await cloudPage.check('input[name=Sure]');
      await cloudPage.click('button[type=submit].mat-btn--danger');
      await Promise.all([cloudPage.waitForURL(u => u.pathname === '/'), cloudPage.locator('dialog[open] button[value=ok]').click()]);
      const free = await (await fetch(service.base + '/api/v1/names/' + name)).json();
      expectTrue(free.available, name + ' is free again');
    });
  } finally {
    await portal.close();
    await service.stop();
  }
}

// The App Builder (docs/ARCHITECTURE.md "The App Builder"): its pages light, dark and on a phone, the app of the home screen; with MATOS_E2E_AI_STUB (the catalog id
// of the stub of builder-stub/, which plays MatAi) the whole of it: a template fills the form, the app is planned with the AI first (the plan streamed live, its
// question answered), written (a refused answer and a failed smoke test fixed by the AI), tried, reviewed with its options and installed; a question answered with a
// suggestion that builds version 2 (the AI remembers the conversation); the settings (a name of the person's, the model, new versions wait), version 3 waiting and
// applied, the options deployed, the files and the zip, two versions compared, a slow answer stopped, the workspace light, dark, on a phone and in a window of the
// home screen; version 1 taken back, backed up and removed, then the stub removed. MATOS_E2E_ONLY=builder runs only that section.
async function builder(page, signedIn, modes) {
  for (const [mode, options] of modes) {
    const { ctx, page: p } = await signedIn(options);
    await check(`builder: the list, the form and a template load (${mode}), one h1, no sideways scroll`, async () => {
      for (const url of ['/Builder', '/Builder/New', '/Builder/New?template=recipes']) {
        const response = await p.goto(BASE + url, { waitUntil: 'networkidle' });
        expectEqual(response.status(), 200, url + ' status');
        expectEqual(await p.locator('h1').count(), 1, url + ' h1');
        const wide = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px`);
        expectEqual(await p.locator('[style]').count(), 0, url + ' inline styles');
        if (process.env.MATOS_E2E_SHOTS && url.includes('template')) {
          const size = p.viewportSize();
          await p.setViewportSize({ width: size.width, height: 2000 });
          await p.screenshot({ path: require('path').join(process.env.MATOS_E2E_SHOTS, `builder-new-${mode}.png`) });
          await p.setViewportSize(size);
        }
      }
    });
    await ctx.close();
  }

  await check('builder: the App Builder is an app of the home screen (All apps, a page, the dock) and in the menu', async () => {
    await page.goto(BASE + '/');
    expectEqual(await page.locator('#os-folder-system a[href="/Builder"]').count(), 0, 'no longer only a tile in the folder System');
    expectEqual(await page.locator('[data-home-key="s:builder"]').count(), 1, 'a thing of the home screen, so All apps lists it');
    await page.goto(BASE + '/Jobs');
    expectTrue(await page.locator('.mat-nav a[href="/Builder"]').count() >= 1, 'the item of the menu');
  });

  await check('builder: a template fills the form, and the plan with the AI is the default', async () => {
    await page.goto(BASE + '/Builder/New');
    expectTrue(await page.locator('[data-builder-templates] a[data-template]').count() >= 8, 'the templates');
    await Promise.all([page.waitForURL(/template=recipes/), page.click('a[data-template="recipes"]')]);
    expectTrue((await page.inputValue('#Input_Description')).includes('recipe'), 'the description of the template');
    expectEqual(await page.inputValue('#Input_Name'), 'Recipe box', 'its name');
    expectEqual(await page.locator('a[data-template="recipes"][aria-current="true"]').count(), 1, 'the template is marked');
    expectTrue(await page.isChecked('#Input_PlanFirst'), 'Plan it with the AI first is on');
  });

  const stub = process.env.MATOS_E2E_AI_STUB;
  if (!stub) {
    console.log('  (MATOS_E2E_AI_STUB=aistub builds an app for real: tests/e2e/builder-stub)');
    return;
  }

  const container = slug => execFileSync('docker', ['ps', '--filter', `label=matos.instance=${slug}`, '--format', '{{.Names}}']).toString().trim().split('\n').filter(Boolean)[0];
  const answer = slug => { const c = container(slug); return c ? execFileSync('docker', ['exec', c, 'wget', '-qO-', 'http://127.0.0.1:8080/']).toString() : ''; };
  const until = async (what, test, minutes = 4) => {
    const deadline = Date.now() + minutes * 60000;
    for (;;) {
      try { if (await test()) { return; } } catch { /* not yet */ }
      if (Date.now() > deadline) { throw new Error(what + ' did not happen in ' + minutes + ' minutes'); }
      await page.waitForTimeout(3000);
    }
  };
  // The job of the version the conversation shows live: its log once it ended (the page reads itself again when the job starts, so the log is there).
  const liveJob = async () => {
    const pre = page.locator('[data-builder-live] [data-job-log]');
    await pre.waitFor({ state: 'attached', timeout: 60000 });
    const id = await pre.getAttribute('data-job-id');
    const deadline = Date.now() + 15 * 60000;
    for (;;) {
      const job = await page.evaluate(async i => (await fetch('/api/jobs/' + i + '/log', { headers: { Accept: 'application/json' } })).json(), id);
      if (job.finished) {
        if (job.status !== 'Succeeded') { throw new Error(`the build ${job.status}: ${job.error || ''} ${job.text.split('\n').filter(Boolean).slice(-4).join(' | ')}`); }
        return job.text;
      }
      if (Date.now() > deadline) { throw new Error('the build did not end'); }
      await page.waitForTimeout(2000);
    }
  };
  // The page shows the live card until the work ends, then reads itself again.
  const settled = async (minutes = 4) => page.waitForFunction(() => !document.querySelector('[data-builder-live]') && document.readyState === 'complete', null, { timeout: minutes * 60000 });
  const tail = log => log.split('\n').filter(Boolean).slice(-3).join(' | ');

  let stubId = null;
  let appUrl = null;
  let appId = null;
  let slug = null;
  try {
    await check(`builder: the stub of MatAi (${stub}) is installed`, async () => {
      await page.goto(`${BASE}/Store/Install?id=${stub}`);
      await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('form.mat-form button[type=submit].mat-btn--primary').first().click()]);
      await jobEnds(page, 6);
      await page.goto(BASE + '/Apps');
      const href = await page.locator('a[href*="/Apps/Details?id="]', { hasText: 'AI stub' }).first().getAttribute('href');
      stubId = new URL(BASE + href).searchParams.get('id');
    });

    await check('builder: an app is planned with the AI first: the plan comes live, then its question with suggested answers', async () => {
      await page.goto(BASE + '/Builder/New');
      await page.fill('#Input_Description', 'A single page for the checks that says which version it is.');
      await page.fill('#Input_Name', 'E2E Page');
      await page.selectOption('#Input_Stack', 'static');
      await page.uncheck('#Input_MatUi');
      await page.uncheck('#Input_Identity');
      await page.check('#Input_PlanFirst');
      await Promise.all([page.waitForURL(/\/Builder\/App\?id=/), page.click('form[data-builder-new] button[type=submit]')]);
      appUrl = page.url().split('#')[0];
      appId = new URL(appUrl).searchParams.get('id');
      expectTrue((await page.locator('.mv-chat__item--me').first().innerText()).includes('single page for the checks'), 'the description is the first message');
      await page.waitForFunction(() => { const t = document.querySelector('[data-builder-live] [data-live-text]'); return !!t && !t.hidden && t.textContent.includes('I would build'); }, null, { timeout: 60000 });
      expectTrue((await page.locator('[data-live-phase]').innerText()).includes('Planning'), 'the step is named');
      await settled();
      const plan = page.locator('.mv-chat__item--ai').first();
      expectTrue((await plan.innerText()).includes('the start page with the word'), 'the plan, with its list');
      expectEqual(await plan.locator('.mv-reply li').count(), 2, 'the list of the plan is a list');
      expectEqual(await plan.locator('input[type=radio][name="Answers[0]"]').count(), 2, 'the question with two suggested answers');
      expectTrue(await plan.locator('input[type=radio][value="Plainly"]').isChecked(), 'the first suggestion is chosen');
    });

    await check('builder: the plan is built with the answer; MatOS refuses the answer without an icon, the smoke test finds no health path, the AI fixes both', async () => {
      await page.locator('.mv-chat__item--ai').first().locator('label.mat-choice', { hasText: 'With a big heading' }).click();
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.click('form[data-builder-answer] button[value=true]')]);
      const log = await liveJob();
      expectTrue(log.includes('Refused: There is no icon.svg'), 'the first answer was refused for its icon');
      expectTrue(log.includes('The AI fixes it (attempt 1'), 'and went back to the AI');
      expectTrue(log.includes('It did not start as it should') && log.includes('/healthz'), 'the smoke test found no health path: ' + tail(log));
      expectTrue(log.includes('The AI fixes it (attempt 2'), 'and went back to the AI again');
      expectTrue(log.includes('It started and answered'), 'then it started and answered: ' + tail(log));
      expectTrue(log.includes('Version 1 of') && log.includes('is built'), 'then it was built: ' + tail(log));
      await page.goto(appUrl);
      const version = page.locator('[data-version="1"]');
      const text = await version.innerText();
      expectTrue(text.includes('Built'), 'version 1 is built');
      expectTrue(text.includes('as planned, with your answers'), 'the plan and the answers went to the AI: ' + text);
      expectTrue(text.includes('fixed by the AI 2×'), 'it says the AI fixed it twice');
      expectTrue(await version.locator('.mv-checks__item--ok').count() >= 5, 'the checklist: the source, the image, the start, the health path, the start page, the icon');
      expectTrue((await version.locator('.mv-checks').textContent()).includes('It answers /healthz'), 'the health path was asked');
      expectTrue((await version.locator('.mv-checks-fold > summary').innerText()).includes('checks passed'), 'the checklist is one line while all is well');
      expectEqual(await version.locator('details.mv-checks-fold[open]').count(), 0, 'and folded');
      const planText = await page.locator('.mv-chat__item--ai').first().innerText();
      expectTrue(planText.includes('Built as version 1'), 'the plan says what it became');
      expectTrue(planText.includes('How should the page greet? → With a big heading'), 'and shows the answer given: ' + planText);
      expectEqual(await page.locator('form[data-builder-answer]').count(), 0, 'its questions are no longer open');
      expectEqual(await page.locator('.mv-apphead img').count(), 1, 'the icon the AI drew is shown');
      const icon = await page.locator('.mv-apphead img').getAttribute('src');
      const response = await page.request.get(BASE + icon);
      expectEqual(response.headers()['content-type'], 'image/svg+xml; charset=utf-8', 'the icon is a picture');
      expectTrue((response.headers()['content-security-policy'] || '').includes('sandbox'), 'served sandboxed');
      slug = new URL(BASE + icon).pathname.split('/').pop();
      expectEqual(execFileSync('docker', ['ps', '-a', '--filter', `label=matos.builder.try=${slug}`, '--format', '{{.Names}}']).toString().trim(), '', 'the smoke test left nothing behind');
    });

    await check('builder: a question is answered live with a suggestion; nothing is built', async () => {
      await page.goto(appUrl);
      await page.click('[data-builder-ask]');
      await page.fill('#Prompt', 'Where is the text of the page?');
      // Enter sends (Shift+Enter is a new line), with the mode chosen in the composer.
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.press('#Prompt', 'Enter')]);
      await page.waitForSelector('[data-builder-suggestion]', { timeout: 120000 });
      const reply = page.locator('.mv-chat__item--ai').last();
      expectTrue((await reply.innerText()).includes('site/index.html'), 'the answer');
      expectEqual(await reply.locator('.mv-reply code').count(), 1, 'code in backticks is code');
      expectEqual(await page.locator('[data-version-item]').count(), 1, 'no version was built');
    });

    for (const [mode, options] of [['desktop', { viewport: { width: 1280, height: 800 } }], ['phone', { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }]]) {
      await check(`builder: the conversation (${mode}) opens at the newest turn, the composer is in view without scrolling, Jump to latest, Shift+Enter`, async () => {
        const { ctx, page: p } = await signedIn(options);
        try {
          await p.goto(appUrl, { waitUntil: 'networkidle' });
          const size = p.viewportSize();
          const box = await p.locator('#composer').boundingBox();
          expectTrue(!!box && box.y >= 0 && box.y + box.height <= size.height + 1, `the composer is in view: ${JSON.stringify(box)} in ${size.height}px`);
          const at = await p.evaluate(() => {
            const sc = document.querySelector('[data-builder-scroll]');
            const main = document.querySelector('.mat-main');
            // tall as builder.js counts it: Jump to latest shows only 48px or more above the newest turn
            return { gap: sc.scrollHeight - sc.scrollTop - sc.clientHeight, tall: sc.scrollHeight - sc.clientHeight >= 56, main: main.scrollHeight - main.clientHeight };
          });
          expectTrue(at.gap < 2, 'the conversation opens at the newest turn: ' + at.gap + 'px below');
          expectTrue(at.main <= 1, 'the page itself does not scroll: ' + at.main + 'px');
          if (!at.tall) {
            console.log(`  note  builder (${mode}): the conversation fits, Jump to latest is not tried here`);
          } else {
            await p.evaluate(() => { const sc = document.querySelector('[data-builder-scroll]'); sc.scrollTop = 0; sc.dispatchEvent(new Event('scroll')); });
            await p.locator('[data-builder-jump]').waitFor({ state: 'visible', timeout: 5000 });
            await p.click('[data-builder-jump]');
            await p.waitForFunction(() => { const sc = document.querySelector('[data-builder-scroll]'); return sc.scrollHeight - sc.scrollTop - sc.clientHeight < 2; }, null, { timeout: 5000 });
            await p.locator('[data-builder-jump]').waitFor({ state: 'hidden', timeout: 5000 });
          }
          const before = p.url();
          await p.fill('#Prompt', 'one');
          await p.press('#Prompt', 'Shift+Enter');
          await p.keyboard.type('two');
          expectEqual(await p.inputValue('#Prompt'), 'one\ntwo', 'Shift+Enter makes a new line');
          expectEqual(p.url(), before, 'and sends nothing');
          // On a touch screen Enter alone is a new line too (the button sends): only where the browser says the pointer is coarse.
          if (mode === 'phone' && !(await p.evaluate(() => matchMedia('(pointer: fine)').matches))) {
            await p.fill('#Prompt', 'three');
            await p.press('#Prompt', 'Enter');
            await p.keyboard.type('four');
            expectEqual(await p.inputValue('#Prompt'), 'three\nfour', 'Enter makes a new line on a touch screen');
            expectEqual(p.url(), before, 'and sends nothing there');
          }
          await p.fill('#Prompt', '');
          expectEqual(await p.locator('[style]').count(), 0, 'no inline styles');
          const wide = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expectTrue(wide <= 1, `the conversation scrolls sideways by ${wide}px`);
          await p.goto(BASE + '/Builder');
          expectTrue(await p.locator('a.mv-bapp').count() >= 1, 'the built apps are cards');
        } finally {
          await ctx.close();
        }
      });
    }

    await check('builder: the review shows the options, the volumes and the checks; it is installed and answers', async () => {
      await page.goto(appUrl);
      await Promise.all([page.waitForURL(/\/Builder\/Review/), page.locator('a[href*="/Builder/Review"]').click()]);
      const entry = await page.locator('[data-builder-entry]').textContent();
      expectTrue(entry.includes(`matos-made/${slug}:1`) && entry.includes('pull_policy: never') && entry.includes('/source:ro'), 'the entry names the local image and the source read-only');
      expectTrue(entry.includes('GREETING: ${GREETING:-}') && entry.includes('- notes:/notes'), 'the option and the volume of the manifest');
      expectEqual(await page.inputValue('#option-GREETING'), 'Hello', 'the option with its default');
      expectTrue(await page.locator('.mv-checks__item--ok').count() >= 5, 'what was checked');
      await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.click('form[data-builder-review] button[type=submit]')]);
      await jobEnds(page, 6);
      await until('the app answers "Version one"', async () => answer(slug).includes('Version one'), 2);
      await page.goto(appUrl);
      expectEqual(await page.locator('a[href*="/Apps/Open"]').count(), 1, 'Open is offered');
    });

    await check('builder: the suggestion builds version 2 (the AI remembers the conversation) and the installed app follows', async () => {
      await page.goto(appUrl);
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.click('[data-builder-suggestion]')]);
      const log = await liveJob();
      expectTrue(log.includes('to version 2 by job'), 'the update was queued: ' + tail(log));
      await until('the app answers "Version two"', async () => answer(slug).includes('Version two'), 5);
      await page.goto(appUrl);
      expectTrue((await page.locator('[data-version="2"]').innerText()).includes('I remember the conversation'), 'the conversation went with the change');
    });

    await check('builder: the settings: a name of the person\'s, the models of MatAi, and new versions wait', async () => {
      await page.goto(BASE + '/Builder/Settings?id=' + appId);
      const models = await page.locator('#Input_Model option').allInnerTexts();
      expectTrue(models.some(m => m.includes('stub-large')), 'the models MatAi lists: ' + models.join(', '));
      await page.fill('#Input_Name', 'E2E Page Ours');
      await page.uncheck('#Input_AutoApply');
      await Promise.all([page.waitForURL(/\/Builder\/Settings/), page.click('form[data-builder-settings] button[type=submit]')]);
      expectEqual(await page.locator('h1').innerText(), 'E2E Page Ours', 'the name is the person\'s');
      expectEqual(await page.inputValue('#Input_Name'), 'E2E Page Ours', 'and kept');
      expectTrue(!(await page.isChecked('#Input_AutoApply')), 'new versions wait');
    });

    await check('builder: the chip of the model becomes a menu of the models of MatAi (Space opens it); a model is chosen and taken back', async () => {
      await page.goto(appUrl);
      const chip = page.locator('#composer [data-builder-model]');
      const label = page.locator('#composer [data-builder-model] .mv-composer__label');
      expectTrue((await chip.getAttribute('aria-label')).includes(await label.innerText()), 'its name holds the words it shows');
      await page.waitForSelector('#composer [data-builder-model][data-menu-toggle]', { timeout: 15000 });
      const menu = page.locator('#builder-models');
      await chip.focus();
      await page.keyboard.press('Space');
      await menu.waitFor({ state: 'visible', timeout: 5000 });
      expectTrue(await menu.locator('.mat-menu__item', { hasText: 'stub-large' }).count() >= 1, 'the models MatAi lists');
      await menu.locator('.mat-menu__item', { hasText: 'stub-large' }).first().click();
      await page.locator('#composer [data-builder-model] .mv-composer__label', { hasText: 'stub-large' }).waitFor({ timeout: 10000 });
      await page.waitForSelector('#composer [data-builder-model][data-menu-toggle]', { timeout: 15000 });
      await chip.click();
      await menu.waitFor({ state: 'visible', timeout: 5000 });
      expectTrue((await menu.locator('[aria-checked="true"]').innerText()).includes('stub-large'), 'the model chosen is ticked');
      await menu.locator('.mat-menu__item', { hasText: 'The model of the binding' }).click();
      await page.locator('#composer [data-builder-model] .mv-composer__label', { hasText: 'MatAi\'s model' }).waitFor({ timeout: 10000 });
    });

    await check('builder: version 3 waits for the person; the entry shows what changes; Apply updates the installed app', async () => {
      await page.goto(appUrl);
      await page.click('[data-builder-build]');
      await page.fill('#Prompt', 'Make the page say Version three.');
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.click('[data-builder-send]')]);
      const log = await liveJob();
      expectTrue(log.includes('stays on version 2 until you apply version 3'), 'the installed app waits: ' + tail(log));
      expectTrue(answer(slug).includes('Version two'), 'it still answers version 2');
      await page.goto(appUrl);
      expectEqual(await page.locator('h1').innerText(), 'E2E Page Ours', 'the AI did not take the name back');
      // The redeploy the name asked for may still run: the offer to apply waits for it.
      await until('the waiting version is offered', async () => { await page.goto(BASE + '/Builder/Entry?id=' + appId); return await page.locator('[data-builder-waits]').count() === 1; }, 2);
      expectTrue((await page.locator('.mv-diff').first().innerText()).includes(`matos-made/${slug}:3`), 'the entry of version 3 against the one installed');
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.click('[data-builder-waits] button[type=submit]')]);
      await until('the app answers "Version three"', async () => answer(slug).includes('Version three'), 5);
    });

    await check('builder: the options of the installed app are changed and it is deployed with them', async () => {
      await page.goto(BASE + '/Builder/Settings?id=' + appId);
      await page.fill('#option-GREETING', 'Hi there');
      await Promise.all([page.waitForURL(/\/Builder\/Settings/), page.click('form[data-builder-options] button[type=submit]')]);
      await until('the container has the option', async () => execFileSync('docker', ['inspect', container(slug), '--format', '{{range .Config.Env}}{{println .}}{{end}}']).toString().includes('GREETING=Hi there'), 4);
      await page.goto(BASE + '/Builder/Settings?id=' + appId);
      expectEqual(await page.inputValue('#option-GREETING'), 'Hi there', 'the page shows the value');
    });

    await check('builder: the files of a version, one shown, the zip, and two versions compared', async () => {
      await page.goto(`${BASE}/Builder/Files?id=${appId}&n=3&file=site/index.html`);
      expectTrue((await page.locator('[data-builder-file]').innerText()).includes('Version three'), 'the file of version 3');
      expectTrue(await page.locator('.mv-files__file', { hasText: 'healthz' }).count() === 1, 'the list has the files the fixes added');
      const zip = await page.request.get(`${BASE}/builder/source/${appId}/3`);
      expectEqual(zip.status(), 200, 'the zip');
      expectEqual(zip.headers()['content-type'], 'application/zip', 'a zip');
      expectTrue((await zip.body()).subarray(0, 2).toString() === 'PK', 'a real zip');
      await page.goto(`${BASE}/Builder/Versions?id=${appId}`);
      expectEqual(await page.locator('#versions-list > li, ol.mv-builder-history > li').count(), 3, 'three versions');
      await page.selectOption('#compare-from', '1');
      await page.selectOption('#compare-to', '3');
      await Promise.all([page.waitForURL(/\/Builder\/Version\?/), page.click('form[data-builder-compare] button[type=submit]')]);
      const diff = await page.locator('.mv-diff').first().innerText();
      expectTrue(diff.includes('Version one') && diff.includes('Version three'), 'version 1 against version 3');
    });

    await check('builder: a slow answer is stopped', async () => {
      await page.goto(appUrl);
      await page.click('[data-builder-ask]');
      await page.fill('#Prompt', 'Answer SLOW please.');
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.click('[data-builder-send]')]);
      await page.waitForFunction(() => { const t = document.querySelector('[data-builder-live] [data-live-text]'); return !!t && !t.hidden && t.textContent.length > 0; }, null, { timeout: 60000 });
      // While the AI works the composer stays: Stop instead of Send, and what is written there is kept as a draft.
      expectEqual(await page.locator('#composer [data-builder-stop]').count(), 1, 'Stop is in the composer');
      expectEqual(await page.locator('#composer [data-builder-send]').count(), 0, 'nothing is sent while the AI works');
      expectEqual(await page.locator('[data-builder-live] button', { hasText: 'Stop' }).count(), 0, 'the live card has no Stop of its own');
      expectTrue(await page.evaluate(() => { const sc = document.querySelector('[data-builder-scroll]'); return sc.scrollHeight - sc.scrollTop - sc.clientHeight < 60; }), 'the conversation follows the words of the AI');
      await page.fill('#Prompt', 'Kept while the AI works');
      // Enter while the AI works: the hint lights up (the sign that nothing was sent) and no message goes to the server.
      const posted = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/Builder/App'), { timeout: 1500 }).then(() => true, () => false);
      await page.press('#Prompt', 'Enter');
      await page.waitForSelector('#composer-hint.mv-composer__hint--flash', { timeout: 2000 });
      expectTrue(!(await posted), 'Enter sends nothing while the AI works');
      expectTrue(page.url().startsWith(appUrl) && await page.locator('#composer [data-builder-stop]').count() === 1, 'Stop stays in the composer');
      const draftKey = 'matos.builder.draft.' + appId;
      await page.waitForFunction(k => (JSON.parse(sessionStorage.getItem(k) || 'null') || {}).text === 'Kept while the AI works', draftKey, { timeout: 5000 });
      await page.locator('[data-builder-stop]').click();
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.locator('dialog.mat-dialog[open] button[value=ok]').click()]);
      await page.waitForFunction(() => !document.querySelector('[data-builder-live]'), null, { timeout: 30000 });
      await page.goto(appUrl);
      expectTrue((await page.locator('.mv-chat__item--ai').last().innerText()).includes('Stopped by you'), 'the answer says it was stopped');
      expectEqual(await page.locator('#composer [data-builder-send]').count(), 1, 'Send is back');
      expectEqual(await page.inputValue('#Prompt'), 'Kept while the AI works', 'the draft was kept for the tab');
      await page.fill('#Prompt', '');
      await page.waitForFunction(k => sessionStorage.getItem(k) === null, draftKey, { timeout: 5000 });
    });

    await check('builder: Fix from its log builds a new version from the log of the installed app, which waits for it', async () => {
      await page.goto(appUrl);
      await page.fill('#Prompt', '');
      await page.click('#composer [data-builder-log]');
      const what = await Promise.race([
        page.locator('[data-builder-live] [data-job-log]').waitFor({ state: 'attached', timeout: 60000 }).then(() => 'live'),
        page.locator('.mat-alert, .mat-toast', { hasText: 'The log of the app is empty' }).first().waitFor({ timeout: 60000 }).then(() => 'empty'),
      ]);
      if (what === 'empty') {
        console.log('  note  builder: the log of the installed app is empty, so Fix from its log refused (as it should)');
        return;
      }
      const log = await liveJob();
      expectTrue(log.includes('until you apply version 4'), 'version 4 is built and the installed app waits: ' + tail(log));
      await page.goto(appUrl);
      expectTrue((await page.locator('[data-chat-key="v4q"]').innerText()).includes('with the log of the installed app'), 'the request says it came from the log');
      expectTrue((await page.locator('[data-version="4"]').innerText()).includes('Built'), 'version 4 is built');
      expectTrue(answer(slug).includes('Version three'), 'the installed app still answers version 3');
    });

    for (const [mode, options] of modes) {
      const { ctx, page: p } = await signedIn(options);
      await check(`builder: the workspace of an app (${mode}): its five tabs, one h1, no sideways scroll`, async () => {
        for (const tab of ['App', 'Files', 'Versions', 'Settings', 'Entry']) {
          const url = `/Builder/${tab}?id=${appId}`;
          const response = await p.goto(BASE + url, { waitUntil: 'networkidle' });
          expectEqual(response.status(), 200, url + ' status');
          expectEqual(await p.locator('h1').count(), 1, url + ' h1');
          expectEqual(await p.locator('nav.mat-tabs a').count(), 5, url + ' tabs');
          expectEqual(await p.locator('nav.mat-tabs a[aria-current="page"]').count(), 1, url + ' the tab of the page');
          const wide = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expectTrue(wide <= 1, `${url} scrolls sideways by ${wide}px`);
          expectEqual(await p.locator('[style]').count(), 0, url + ' inline styles');
          if (process.env.MATOS_E2E_SHOTS) {
            // The shell scrolls inside the page, so a tall window shows all of it.
            const size = p.viewportSize();
            await p.setViewportSize({ width: size.width, height: 2600 });
            await p.screenshot({ path: require('path').join(process.env.MATOS_E2E_SHOTS, `builder-${tab.toLowerCase()}-${mode}.png`) });
            await p.setViewportSize(size);
          }
        }
      });
      await ctx.close();
    }

    await check('builder: the workspace in a window of the home screen', async () => {
      const own = await signedIn({ viewport: { width: 1360, height: 900 } });
      await own.page.goto(`${BASE}/#/Builder/App?id=${appId}`);
      await own.page.waitForSelector('.os-window.is-active .os-window__frame', { timeout: 20000 });
      const frame = own.page.frameLocator('.os-window.is-active .os-window__frame');
      await frame.locator('html.mv-in-window').waitFor({ timeout: 20000 });
      expectEqual(await frame.locator('nav.mat-tabs a').count(), 5, 'the tabs in the window');
      expectEqual(await frame.locator('#composer').count(), 1, 'the message box');
      await frame.locator('nav.mat-tabs a', { hasText: 'Files' }).click();
      await frame.locator('[data-builder-file]').waitFor({ timeout: 20000 });
      const wide = await frame.locator('html').evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      expectTrue(wide <= 1, `the files scroll sideways by ${wide}px in the window`);
      if (process.env.MATOS_E2E_SHOTS) { await own.page.screenshot({ path: require('path').join(process.env.MATOS_E2E_SHOTS, 'builder-window.png') }); }
      await own.ctx.close();
    });

    await check('builder: version 1 is taken back (undo) and the app answers it again', async () => {
      await page.goto(appUrl);
      await page.locator('[data-version="1"] button', { hasText: 'Use this version' }).click();
      await Promise.all([page.waitForURL(u => u.href.startsWith(appUrl)), page.locator('dialog.mat-dialog[open] button[value=ok]').click()]);
      await until('the app answers "Version one" again', async () => answer(slug).includes('Version one'), 5);
      await page.goto(appUrl);
      expectTrue((await page.locator('[data-version="1"]').innerText()).includes('In use'), 'version 1 is in use');
    });

    await check('builder: Back up runs a backup of the app with its source', async () => {
      await page.goto(appUrl);
      await page.click('[data-menu-toggle="builder-more"]');
      await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('#builder-more [data-builder-backup]').click()]);
      await jobEnds(page, 6);
      const mounts = execFileSync('docker', ['inspect', container(slug), '--format', '{{range .Mounts}}{{.Name}}:{{.Destination}}:{{.RW}} {{end}}']).toString();
      expectTrue(mounts.includes('-source:/source:false'), 'the source volume is mounted read-only, so the bundle has it: ' + mounts);
      expectTrue(mounts.includes(':/notes:true'), 'the volume of the manifest is mounted: ' + mounts);
    });

    await check('builder: Remove takes the app, its data, its source and its images', async () => {
      await page.goto(appUrl);
      await page.click('[data-menu-toggle="builder-more"]');
      await page.locator('#builder-more [data-builder-remove]').click();
      await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      await jobEnds(page, 6);
      expectTrue(!container(slug), 'the container is gone');
      const volumes = execFileSync('docker', ['volume', 'ls', '--format', '{{.Name}}']).toString();
      expectTrue(!volumes.split('\n').some(v => v.endsWith(`${slug}-source`)), 'the source volume is gone');
      const images = execFileSync('docker', ['images', `matos-made/${slug}`, '--format', '{{.Tag}}']).toString().trim();
      expectEqual(images, '', 'the images are gone');
      await page.goto(BASE + '/Builder');
      expectEqual(await page.locator('a', { hasText: 'E2E Page' }).count(), 0, 'it is no longer listed');
    });
  } finally {
    if (stubId) {
      await check('builder: the stub of MatAi is removed again', async () => {
        await page.goto(`${BASE}/Apps/Uninstall?id=${stubId}`);
        await page.check('#DeleteData');
        if (await page.locator('#BackupFirst').count() > 0) { await page.uncheck('#BackupFirst'); }
        await page.click('form button.mat-btn--danger');
        await Promise.all([page.waitForURL(/\/Jobs\/Details/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        await jobEnds(page, 6);
      });
    }
  }
}

// App sources (docs/ARCHITECTURE.md "App sources"): the test serves a tiny Git host itself (git's ref advertisement and a zip archive as Gitea gives them, on
// MATOS_E2E_SOURCE_PORT, default 18741), which MatOS reaches at MATOS_E2E_SOURCE_HOST (default host.docker.internal). A source is added in Settings, Store
// (the warning of trust first), fetched as a job, its app shown in the store with the source's pill and the filter Source, its icon served, the problems of its
// files listed (an entry that does not parse, an id of the built-in catalog, an engine), Fetch now with nothing new, a branch that does not exist as the
// source's error, and the source removed again with its apps and files. MATOS_E2E_ONLY=sources runs only that section.
function zipOf(files) {
  const zlib = require('zlib');
  const locals = [];
  const centrals = [];
  let offset = 0;
  for (const [name, text] of files) {
    const nameBuf = Buffer.from(name);
    const data = Buffer.from(text);
    const crc = data.length ? zlib.crc32(data) : 0;
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0); local.writeUInt16LE(20, 4); local.writeUInt16LE(0, 6); local.writeUInt16LE(0, 8);
    local.writeUInt16LE(0, 10); local.writeUInt16LE(0x21, 12); local.writeUInt32LE(crc, 14); local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(data.length, 22); local.writeUInt16LE(nameBuf.length, 26); local.writeUInt16LE(0, 28);
    const central = Buffer.alloc(46);
    central.writeUInt32LE(0x02014b50, 0); central.writeUInt16LE(20, 4); central.writeUInt16LE(20, 6); central.writeUInt16LE(0, 8);
    central.writeUInt16LE(0, 10); central.writeUInt16LE(0, 12); central.writeUInt16LE(0x21, 14); central.writeUInt32LE(crc, 16);
    central.writeUInt32LE(data.length, 20); central.writeUInt32LE(data.length, 24); central.writeUInt16LE(nameBuf.length, 28);
    central.writeUInt32LE(offset, 42);
    locals.push(local, nameBuf, data);
    centrals.push(central, nameBuf);
    offset += 30 + nameBuf.length + data.length;
  }
  const cd = Buffer.concat(centrals);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(files.length, 8); end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(cd.length, 12); end.writeUInt32LE(offset, 16);
  return Buffer.concat([...locals, cd, end]);
}

async function sources(page) {
  const http = require('http');
  const port = parseInt(process.env.MATOS_E2E_SOURCE_PORT || '18741', 10);
  const host = process.env.MATOS_E2E_SOURCE_HOST || 'host.docker.internal';
  const sha = 'e2e0' + Date.now().toString(16).padStart(36, '0');
  const pkt = line => (line.length + 4).toString(16).padStart(4, '0') + line;
  const entry = (id, name, extra = '') => `x-matos:\n  id: ${id}\n  name: ${name}\n  tagline: A test app of a source\n  category: Tools\n  state: integrated\n  icon: icon.svg\n${extra}  ui:\n    service: web\n    port: 80\nservices:\n  web:\n    image: traefik/whoami:v1.10\n`;
  const top = 'apps-' + sha + '/';
  const archive = zipOf([
    [top, ''],
    [top + 'catalog/e2e-hello/matos.yml', entry('e2e-hello', 'E2E Hello')],
    [top + 'catalog/e2e-hello/icon.svg', '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="10" fill="#4a7"/></svg>'],
    [top + 'catalog/broken.yml', 'x-matos:\n  id: Not An Id\n  name: Broken\nservices:\n  a:\n    image: x\n'],
    [top + 'catalog/clash.yml', entry('matfile', 'Not MatFile')],
    [top + 'catalog/engine.yml', entry('e2e-engine', 'An engine', '  core: true\n')],
    [top + 'README.md', '# a test source'],
  ]);
  const refs = pkt('# service=git-upload-pack\n') + '0000' + pkt(`${sha} HEAD\0multi_ack symref=HEAD:refs/heads/main\n`) + pkt(`${sha} refs/heads/main\n`) + '0000';
  const asked = [];
  const server = http.createServer((req, res) => {
    asked.push(req.url);
    if (req.url === '/e2e/apps.git/info/refs?service=git-upload-pack') {
      res.writeHead(200, { 'Content-Type': 'application/x-git-upload-pack-advertisement' });
      return res.end(refs);
    }
    if (req.url === `/e2e/apps/archive/${sha}.zip`) {
      res.writeHead(200, { 'Content-Type': 'application/zip' });
      return res.end(archive);
    }
    res.writeHead(404);
    res.end('not found');
  });
  await new Promise(resolve => server.listen(port, '0.0.0.0', resolve));
  const name = 'E2E source ' + Date.now().toString(36);
  let sourceUrl = null;
  const settle = async () => {
    const deadline = Date.now() + 60000;
    while ((await page.locator('[data-source-state]').innerText()) === 'Fetching' && Date.now() < deadline) {
      await page.waitForTimeout(1500);
      await page.reload();
    }
    return page.locator('[data-source-state]').innerText();
  };

  try {
    await check('sources: Settings, Store lists the fixed catalogs, and adding a source warns about trust first', async () => {
      await page.goto(BASE + '/Settings/Store');
      expectEqual(await page.locator('[data-source-row="built-in"]').count(), 1, 'the built-in catalog is a fixed row');
      expectEqual(await page.locator('[data-source-row="own"]').count(), 1, 'the own files are a fixed row');
      expectEqual(await page.locator('form button[data-app-command="reload-catalog"]').count(), 1, 'Read the catalog again moved here');
      await page.goto(BASE + '/Settings/Source');
      expectTrue(/access to its Docker/.test(await page.locator('[data-source-trust]').innerText()), 'the warning says its apps reach Docker');
      await page.click('form.mat-form button.mat-btn--primary');
      expectTrue(await page.locator('#Input_Name').evaluate(el => el.getAttribute('aria-invalid') === 'true'), 'the browser marks the empty name');
      await page.fill('#Input_Name', name);
      await page.fill('#Input_Url', 'https://github.com/owner');
      await Promise.all([page.waitForLoadState('load'), page.click('form.mat-form button.mat-btn--primary')]);
      expectTrue(/names no repository/.test(await page.locator('.mat-form').innerText()), 'an address without a repository is refused in plain words');
    });

    await check('sources: an added source is fetched as a job and its app is in the store, the problems of its files listed', async () => {
      // a source of an earlier run that stopped in the middle has this repository already ("a source already"), and its app the same id
      await removeLeftovers(page, '/Settings/Store', 'data-source-row', 'E2E source ', 'button.mat-btn--danger[data-confirm]', /\/Settings\/Store$/);
      await page.goto(BASE + '/Settings/Source');
      await page.fill('#Input_Name', name);
      await page.fill('#Input_Url', `http://${host}:${port}/e2e/apps`);
      await page.fill('#Input_Path', 'catalog');
      await submitTo(page, /\/Settings\/Source\?id=\d+/, () => page.click('form.mat-form button.mat-btn--primary'));
      sourceUrl = page.url();
      const state = await settle();
      const why = (await page.locator('[data-source-error]').count()) ? await page.locator('[data-source-error]').innerText() : 'asked: ' + asked.join(' ');
      expectEqual(state, 'Problems', 'the state after the fetch (' + why + ')');
      expectEqual(await page.locator('[data-source-app]').evaluateAll(els => els.map(e => e.getAttribute('data-source-app'))), ['e2e-hello'], 'its one good app');
      const problems = await page.locator('[data-source-problems]').innerText();
      expectTrue(/catalog\/broken\.yml/.test(problems), 'an entry that does not parse is listed');
      expectTrue(/matfile is already an app of the built-in catalog/.test(problems), 'an id of the built-in catalog is a conflict');
      expectTrue(/core: true/.test(problems), 'an engine is refused');
      expectTrue(asked.includes(`/e2e/apps/archive/${sha}.zip`), 'the archive of the commit was asked for');
    });

    const id = sourceUrl ? new URL(sourceUrl).searchParams.get('id') : null;
    await check('sources: the app shows in the store with the pill of the source, the filter Source and its page; its icon is served as a picture', async () => {
      expectTrue(id, 'the source was added');
      await page.goto(BASE + `/Store?source=source-${id}`);
      const card = page.locator('.mv-store-app', { has: page.locator('a[href="/Store/Install?id=e2e-hello"]') });
      expectEqual(await page.locator('.mv-store-app').count(), 1, 'the filter shows only the apps of the source');
      expectEqual(await card.locator('[data-store-source]').innerText(), name, 'the pill names the source');
      expectTrue(/Third-party/.test(await card.innerText()), 'an app of a source is third-party');
      expectTrue(await page.locator(`#store-filter [value="source-${id}"]`).count() > 0, 'the filter Source offers it');
      await page.goto(BASE + '/Store/Install?id=e2e-hello');
      expectTrue((await page.locator('[data-store-source-note]').innerText()).includes(name), 'its page says where it comes from');
      const icon = await page.evaluate(async u => { const r = await fetch(u); return { status: r.status, type: r.headers.get('content-type') || '', csp: r.headers.get('content-security-policy') || '' }; },
        `/store/source/${id}/catalog/e2e-hello/icon.svg`);
      expectEqual(icon.status, 200, 'the icon is served');
      expectTrue(icon.type.startsWith('image/svg+xml') && /sandbox/.test(icon.csp), 'as a sandboxed picture');
      expectEqual(await page.evaluate(async u => (await fetch(u)).status, `/store/source/${id}/catalog/broken.yml`), 404, 'only pictures are served');
    });

    await check('sources: Fetch now finds nothing new; a branch that does not exist is the error of the source and its app stays', async () => {
      expectTrue(sourceUrl, 'the source was added');
      await page.goto(sourceUrl);
      await Promise.all([page.waitForURL(/\/Settings\/Source\?id=/), page.click('button[data-app-command="fetch-source"]')]);
      const job = new URL(BASE + await page.locator('a[href^="/Jobs/Details?id="]').getAttribute('href')).searchParams.get('id');
      await page.goto(BASE + '/Jobs/Details?id=' + job);
      expectTrue(/Nothing new since the last fetch/.test(await jobEnds(page, 2)), 'the same commit is not downloaded again');
      await page.goto(sourceUrl);
      await page.fill('#Input_Branch', 'no-such-branch');
      await Promise.all([page.waitForURL(/\/Settings\/Source\?id=/), page.click('form.mat-form button.mat-btn--primary')]);
      expectEqual(await settle(), 'Error', 'the state');
      expectTrue(/no branch no-such-branch/.test(await page.locator('[data-source-error]').innerText()), 'the error in plain words');
      expectEqual(await page.locator('[data-source-app="e2e-hello"]').count(), 1, 'the apps of the last good fetch stay');
    });
  } finally {
    await check('sources: removing the source takes its apps out of the store and its files away', async () => {
      if (!sourceUrl) {
        // added, but its page was not reached: it goes all the same, so that the next run does not find it
        await removeLeftovers(page, '/Settings/Store', 'data-source-row', name, 'button.mat-btn--danger[data-confirm]', /\/Settings\/Store$/);
        return;
      }

      const id = new URL(sourceUrl).searchParams.get('id');
      await page.goto(sourceUrl);
      await page.locator('button.mat-btn--danger[data-confirm]').click();
      await Promise.all([page.waitForURL(/\/Settings\/Store$/), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      expectEqual(await page.locator(`[data-source-row="${name}"]`).count(), 0, 'the list no longer has it');
      expectEqual((await page.goto(BASE + '/Store/Install?id=e2e-hello')).status(), 404, 'its app left the store');
      // the icon was cached by the browser a moment ago: ask the server
      expectEqual(await page.evaluate(async u => (await fetch(u, { cache: 'no-store' })).status, `/store/source/${id}/catalog/e2e-hello/icon.svg`), 404, 'its files are gone');
    });
    server.close();
  }
}

// ---- People (docs/ARCHITECTURE.md "People") ----------------------------------------------------------------------------------------------------------------------
// The switch "Give <app> to <who>" of the page Access is the toolkit's switch: its box takes no pointer, the label does.
async function giveOn(page) {
  if (!(await page.isChecked('#access-given'))) {
    await page.click('label.mat-switch:has(#access-given)');
  }
  expectTrue(await page.isChecked('#access-given'), 'the app is given');
}

// A person's page (head, tabs, the menu of the account, Deactivate and Activate), joining and leaving a group through the picker of the tab Groups, the group in the
// head and in the row of the list (also on a phone, where the column Groups stays and each group links to its page), the person's and the group's pages light, dark
// and on a phone (every tab), a group renamed in its form, a person added on the group's page and taken out there, and MatOS's accounts without Delete in their rows.
// A throwaway person (with a starting password, no mail) and a throwaway group are removed again. Without MatIdentity there are no people.
async function people(page, signedIn, modes) {
  await page.goto(BASE + '/People');
  if (await page.locator('.mat-list .mat-toolbar').count() === 0) {
    console.log('  skip  People needs MatIdentity');
    return;
  }

  const stamp = Date.now().toString(36);
  const display = 'E2E People ' + stamp;
  const userName = 'e2e-people-' + stamp;
  let groupName = 'E2E group ' + stamp;
  let subject = null;
  let groupId = null;

  // The checks of every page (one h1, no sideways scroll, no inline style) on pages that need an id, light, dark and on a phone.
  async function looks(urls) {
    for (const [mode, options] of modes) {
      const { ctx, page: p } = await signedIn(options);
      try {
        for (const url of urls) {
          const response = await p.goto(BASE + url, { waitUntil: 'networkidle' });
          expectEqual(response.status(), 200, `${mode}: ${url} status`);
          await p.evaluate(t => document.documentElement.setAttribute('data-theme', t), mode === 'dark' ? 'dark' : 'light');
          expectEqual(await p.locator('h1').count(), 1, `${mode}: ${url} h1`);
          const wide = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expectTrue(wide <= 1, `${mode}: ${url} scrolls sideways by ${wide}px`);
          expectEqual(await p.locator('[style]').count(), 0, `${mode}: ${url} elements with an inline style`);
        }
      } finally {
        await ctx.close();
      }
    }
  }

  try {
    await check('People: a new person with a starting password lands on their page, tab Apps', async () => {
      await page.goto(BASE + '/People/Edit');
      expectTrue(await page.isChecked('#password-invite'), 'an invitation is the default');
      expectTrue(!(await page.isVisible('#Input_Password')), 'the password waits behind its choice');
      await page.fill('#Input_DisplayName', display);
      await page.fill('#Input_UserName', userName);
      // MatIdentity wants an address for everyone
      await page.fill('#Input_Email', userName + '@example.com');
      await page.check('#password-start');
      await page.fill('#Input_Password', 'Quiet-Harbor-4711');
      await page.fill('#Input_ConfirmPassword', 'Quiet-Harbor-4711');
      await Promise.all([page.waitForURL(/\/People\/Person\?id=.*tab=apps/), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
      subject = new URL(page.url()).searchParams.get('id');
      expectEqual(await page.locator('h1#person-name').innerText(), display, 'the head names the person');
      expectEqual(await page.locator('[data-person-state]').innerText(), 'Active', 'the state');
      expectEqual(await page.locator('[data-person-apps]').count(), 1, 'the tab Apps');
      expectEqual(await page.locator('.mat-tabs .mat-tab').count(), 3, 'Overview, Apps, Groups');
    });

    await check('People: the menu of a person has the actions on the account, Deactivate and Delete', async () => {
      await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject));
      await page.click('[data-menu-toggle="person-more"]');
      const menu = page.locator('#person-more');
      expectTrue(await menu.isVisible(), 'the menu opens');
      for (const label of ['Send a link for a new password', 'Sign out everywhere', 'Deactivate']) {
        expectEqual(await menu.locator('.mat-menu__item', { hasText: label }).count(), 1, label);
      }
      expectEqual(await menu.locator('.mat-menu__item--danger[data-person-delete]').count(), 1, 'Delete, apart and red');
      await page.keyboard.press('Escape');
      // the overview has the facts, the groups and the apps
      expectEqual(await page.locator('[data-person-groups-card], [data-person-apps-card]').count(), 2, 'the cards Groups and Apps');
      expectTrue(/In no group/.test(await page.locator('.mv-apphero__meta [data-person-groups]').innerText()), 'the head says: in no group');
    });

    await check('Person: Deactivate (asked first) disables the person, Activate brings them back', async () => {
      await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject));
      await page.click('[data-menu-toggle="person-more"]');
      await page.locator('#person-more .mat-menu__item', { hasText: 'Deactivate' }).click();
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await page.locator('[data-person-state]', { hasText: 'Disabled' }).waitFor();
      expectEqual(await page.locator('#person-more .mat-menu__item', { hasText: 'Activate' }).count(), 1, 'the menu offers Activate');
      await page.click('[data-menu-toggle="person-more"]');
      await page.locator('#person-more .mat-menu__item', { hasText: /^Activate$/ }).click();
      await page.locator('[data-person-state]', { hasText: 'Active' }).waitFor();
      expectEqual(await page.locator('#person-more .mat-menu__item', { hasText: 'Deactivate' }).count(), 1, 'the menu offers Deactivate again');
    });

    await check('People: a new group is made in its form and lands on its tab Apps', async () => {
      await page.goto(BASE + '/People/GroupEdit');
      await page.fill('#Name', groupName);
      await Promise.all([page.waitForURL(/\/People\/Group\?id=.*tab=apps/), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
      groupId = new URL(page.url()).searchParams.get('id');
      expectEqual(await page.locator('h1#group-name').innerText(), groupName, 'the head names the group');
      expectEqual(await page.locator('[data-group-apps]').count(), 1, 'the tab Apps');
    });

    await check('Groups: a group is renamed in its form and lands on its page', async () => {
      const renamed = groupName + ' renamed';
      await page.goto(BASE + '/People/GroupEdit?id=' + encodeURIComponent(groupId));
      await page.fill('#Name', renamed);
      await Promise.all([page.waitForURL(/\/People\/Group\?id=/), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
      expectEqual(await page.locator('h1#group-name').innerText(), renamed, 'the head has the new name');
      groupName = renamed;
    });

    await check('Person, Groups: the picker adds the person to the group; the head, the list (also on a phone) and the group show it', async () => {
      await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject) + '&tab=groups');
      await page.click('#join-groups-trigger');
      await page.locator('.mat-picker__option', { hasText: groupName }).click();
      await page.keyboard.press('Escape');
      expectEqual(await page.inputValue('#join-groups'), groupId, 'the picker holds the group');
      await page.click('[data-person-join] button[type=submit]');
      const row = page.locator('[data-person-groups-tab] .mat-item', { hasText: groupName });
      await row.waitFor();
      expectEqual(await page.locator('.mv-apphero__meta [data-person-groups] a', { hasText: groupName }).count(), 1, 'the head links the group');
      expectEqual(await row.locator('form.mat-item__aside button[aria-label^="Take"]').count(), 1, 'Remove beside the row, not inside its link');

      const phone = await signedIn({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
      try {
        await phone.page.goto(BASE + '/People?q=' + encodeURIComponent(userName));
        const chip = phone.page.locator(`tr[data-person="${subject}"] [data-person-groups] a.mat-tag`, { hasText: groupName });
        expectTrue(await chip.isVisible(), 'the group is a tag in the row on a phone');
        expectTrue((await chip.getAttribute('href')).includes('/People/Group?id='), 'the tag opens the group');
        const wide = await phone.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expectTrue(wide <= 1, `the list scrolls sideways by ${wide}px`);
      } finally {
        await phone.ctx.close();
      }

      await page.goto(BASE + '/People?group=' + encodeURIComponent(groupId));
      expectEqual(await page.locator(`tr[data-person="${subject}"]`).count(), 1, 'the filter Group finds the person');
      await page.goto(BASE + '/People/Group?id=' + encodeURIComponent(groupId));
      const member = page.locator(`[data-group-members] .mat-item[data-member="${subject}"]`);
      expectEqual(await member.count(), 1, 'the person is a member');
      expectEqual(await member.locator('.mat-item__lead .mat-avatar').count(), 1, 'with an avatar');
      expectEqual(await member.locator('a[href*="/People/Person?id="]').count(), 1, 'that opens the person');
    });

    await check('Person and group: every tab light, dark and on a phone (one h1, no sideways scroll, no inline style)', async () => {
      const person = '/People/Person?id=' + encodeURIComponent(subject);
      const group = '/People/Group?id=' + encodeURIComponent(groupId);
      await looks([person, person + '&tab=apps', person + '&tab=groups', group, group + '&tab=apps']);
    });

    await check('Person, Groups: the person leaves the group again', async () => {
      await page.goto(BASE + '/People/Person?id=' + encodeURIComponent(subject) + '&tab=groups');
      const row = page.locator('[data-person-groups-tab] .mat-item', { hasText: groupName });
      await row.locator('form.mat-item__aside button').click();
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await row.waitFor({ state: 'detached' });
      expectTrue(/In no group/.test(await page.locator('.mv-apphero__meta [data-person-groups]').innerText()), 'the head says: in no group');
    });

    await check('Group: the picker of its page adds the person, the x beside them takes them out again', async () => {
      await page.goto(BASE + '/People/Group?id=' + encodeURIComponent(groupId));
      await page.click('#add-people-trigger');
      await page.locator('.mat-picker__option', { hasText: display }).click();
      await page.keyboard.press('Escape');
      expectEqual(await page.inputValue('#add-people'), subject, 'the picker holds the person');
      await page.click('[data-group-add] button[type=submit]');
      const member = page.locator(`[data-group-members] .mat-item[data-member="${subject}"]`);
      await member.waitFor();
      await member.locator('form.mat-item__aside button').click();
      await page.locator('dialog.mat-dialog[open] button[value=ok]').click();
      await member.waitFor({ state: 'detached' });
      expectTrue(new URL(page.url()).pathname === '/People/Group', 'it stays on the group');
    });

    await check('MatOS accounts: Delete is on the form of an account, not in its row', async () => {
      await page.goto(BASE + '/Users');
      expectEqual(await page.locator('table.mat-table tbody button[aria-label^="Delete"]').count(), 0, 'no Delete in a row');
      const rows = await page.locator('table.mat-table tbody tr').count();
      expectTrue(rows >= 1, 'the accounts are listed');
      expectEqual(await page.locator('table.mat-table tbody tr [data-signs-in]').count(), rows, 'every row says how it signs in');
    });
  } finally {
    await check('People: the throwaway group and person are removed again', async () => {
      if (groupId) {
        await page.goto(BASE + '/People/GroupEdit?id=' + encodeURIComponent(groupId));
        await page.click('button[formaction*="handler=Delete"]');
        await Promise.all([page.waitForURL(u => u.pathname === '/People/Groups'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
      }
      if (subject) {
        await page.goto(BASE + '/People/Edit?id=' + encodeURIComponent(subject));
        await page.click('button[formaction*="handler=Delete"]');
        await Promise.all([page.waitForURL(u => u.pathname === '/People'), page.locator('dialog.mat-dialog[open] .mat-btn--danger').click()]);
        expectEqual(await page.locator(`tr[data-person="${subject}"]`).count(), 0, 'the person is gone');
      }
    });
  }
}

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
