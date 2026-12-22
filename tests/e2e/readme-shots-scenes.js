// The scenes of readme-shots.js: demo() fills the throwaway MatOS through its pages, shots() takes every picture after the first start.
'use strict';

// the apps of the demo, installed from the store as a person would
const DEMO_APPS = ['matdo', 'matdrive', 'uptime-kuma'];

// the backup target of the demo and its tasks
const NAS = { name: 'NAS in the cellar', host: 'nas', user: 'backup', password: 'nas-demo-1' };
const PLANS = [
  { name: 'All apps every night', what: 'all', target: 'NAS in the cellar', repeat: 'Daily', time: '03:00', keep: 'smart' },
  { name: 'MatDo every Saturday', what: 'chosen', apps: ['matdo'], target: 'This machine', repeat: 'Weekly', weekday: 'Saturday', time: '02:30', keep: 'last', keepLast: '4' },
];

module.exports.demo = async function demo(k) {
  const { browser, newPage, sleep, BASE } = k;
  const page = await newPage(browser);
  await dismissTour(page, BASE);
  for (const id of DEMO_APPS) {
    await page.goto(BASE + '/Store/Install?id=' + id);
    const button = page.locator('button.mv-storepage__install.mat-btn--primary:not([disabled])').first();
    if (!(await button.count())) { console.log('  ' + id + ': installed already'); continue; }
    await Promise.all([page.waitForURL(u => !/\/Store\/Install/.test(u.toString()), { timeout: 60000 }), button.click()]);
    const job = (page.url().match(/(\d+)(?!.*\d)/) || [])[1];
    console.log('  ' + id + ': install queued at ' + page.url());
    if (job) { await waitJob(page, job, sleep); }
  }

  // a volume of MatOS's own for the file manager (its files: scripts/readme-shots.sh fills it with pictures of MatOS's wallpapers)
  await visit(page, BASE + '/Volumes');
  if (!(await page.locator('a', { hasText: /^docs$/ }).count())) {
    await visit(page, BASE + '/Volumes/Edit');
    await page.fill('#Input_Name', 'docs');
    await page.fill('#Input_Description', 'Letters, photos and scans of the family');
    await Promise.all([page.waitForLoadState('load'), page.locator('button[type=submit]', { hasText: 'Save' }).first().click()]);
    console.log('  volume docs: ' + page.url());
  }

  // a backup target: the SFTP server "nas" that scripts/readme-shots.sh starts in the engine (atmoz/sftp, the network matos)
  await visit(page, BASE + '/Backups/Targets');
  if (!(await page.getByText(NAS.name).count())) {
    await visit(page, BASE + '/Backups/TargetEdit');
    await page.fill('#Input_Name', NAS.name);
    await page.selectOption('#Input_Kind', 'Sftp').catch(() => {});
    await page.fill('#Input_Host', NAS.host);
    await page.fill('#Input_Folder', '/backups');
    await page.fill('#Input_Username', NAS.user);
    await page.fill('#Input_Password', NAS.password);
    await Promise.all([page.waitForLoadState('load'), page.locator('form button[type=submit]:not([formaction])', { hasText: 'Save' }).first().click()]);
    console.log('  target saved: ' + page.url());
  }

  // two backup tasks, made in the wizard; every answer set at once, then "Create the task"
  for (const plan of PLANS) {
    await visit(page, BASE + '/Backups');
    if (await page.getByText(plan.name, { exact: true }).count()) { continue; }
    await visit(page, BASE + '/Backups/Plan');
    const choose = (name, value) => page.locator('label', { has: page.locator('input[name="' + name + '"][value="' + value + '"]') }).first().click();
    const next = () => page.locator('[data-wizard-next]:visible').first().click();
    await choose('Input.What', plan.what);
    for (const app of plan.apps || []) { await page.locator('label', { has: page.locator('input[name="Input.Apps"][value="' + app + '"]') }).first().click(); }
    await next();
    await page.locator('label', { has: page.locator('input[name="Input.Target"][data-bk-label="' + plan.target + '"]') }).first().click();
    await next();
    await choose('Input.Repeat', plan.repeat);
    if (plan.weekday) { await page.selectOption('#Input_Weekday', { label: plan.weekday }); }
    await page.fill('#Input_Time', plan.time);
    await next();
    await choose('Input.KeepMode', plan.keep);
    if (plan.keepLast) { await page.fill('#Input_KeepLast', plan.keepLast); }
    await next();
    await page.fill('#Input_Name', plan.name);
    await Promise.all([page.waitForURL(u => !/\/Backups\/Plan/.test(u.toString()), { timeout: 30000 }).catch(() => {}), page.locator('[data-wizard-submit]').click()]);
    await page.waitForLoadState('load');
    await sleep(1500);
    console.log('  task ' + plan.name + ': ' + page.url());
    if (/\/Backups\/Plan/.test(page.url())) {
      await page.screenshot({ path: 'C:/Users/Matthias/AppData/Local/Temp/claude/s/588187960450/scratchpad/probe/plan-fail.png', fullPage: true });
      console.log('    ' + (await page.locator('[data-validation-summary], .mat-field.is-invalid, .mat-alert').allInnerTexts().catch(() => [])).join(' | ') + ' invalid: ' + (await page.evaluate(() => [...document.querySelectorAll('.is-invalid input, .is-invalid select, input:invalid, select:invalid')].map(e => e.name + '=' + e.value).join(', '))).replace(/\s+/g, ' '));
    }
  }

  // the nightly task once now (its versions, the strip on top, the last backup of the apps)
  await visit(page, BASE + '/Backups');
  const task = page.locator('a', { hasText: PLANS[0].name }).first();
  if (await task.count()) {
    await Promise.all([page.waitForLoadState('load'), task.click()]);
    const run = page.locator('[data-task-run]:not([disabled])').first();
    if (await run.count()) {
      await Promise.all([page.waitForLoadState('load'), run.click()]);
      console.log('  backing up now: ' + page.url());
      const job = (page.url().match(/Jobs\/Details\?id=(\d+)/) || [])[1];
      if (job) { await waitJob(page, job, sleep); } else { await sleep(90000); }
    }
  }
  await page.context().close();
};

module.exports.shots = async function shots(k) {
  const { browser, newPage, shot, sleep, BASE, DESKTOP, PHONE } = k;
  const page = await newPage(browser);
  await dismissTour(page, BASE);

  // the first start, again where an earlier run of it left a warning
  await visit(page, BASE + '/Setup/Account');
  await shot(page, 'setup-signin', { wait: 1500 });
  // Getting started in its window, as the end of the first start opens it (before the demo apps)
  if (k.wanted('start')) {
    const p = await newPage(browser);
    await win(p, BASE, '/Start');
    await shot(p, 'start', { wait: 1500 });
    await p.context().close();
  }

  // the ids of the apps, read from the list of the apps
  const ids = await appIds(page, BASE);
  console.log('  apps: ' + JSON.stringify(ids));

  // the home screen
  if (k.wanted('home')) { await visit(page, BASE + '/'); await shot(page, 'home', { wait: 2000 }); }
  if (k.wanted('app-menu')) {
    await visit(page, BASE + '/');
    await page.locator('.os-page .os-app', { hasText: 'Drive' }).first().click({ button: 'right' });
    await shot(page, 'app-menu', { wait: 800 });
  }
  if (k.wanted('folder-system')) {
    await visit(page, BASE + '/');
    await page.locator('[data-os-folder="os-folder-system"]').first().click();
    await shot(page, 'folder-system', { wait: 1000 });
  }

  // pages in their window
  const windows = [
    ['app-details', '/Apps/Details?id=' + ids.matdrive],
    ['install-log', '/Jobs/Details?id=' + (process.env.MATOS_SHOTS_INSTALL_JOB || '19')],
    ['tasks', '/Tasks'],
    ['engine-window', '/Engines?id=matdock'],
    ['engines', '/Settings/Engines'],
    ['updates', '/Settings/Updates'],
    ['nodes', '/Settings/Nodes'],
    ['system', '/Settings/System'],
    ['manage', '/Apps/Manage?id=' + ids.matdock],
    ['manage-settings', '/Apps/Manage?id=' + ids.matdock + '&view=settings'],
    ['jobs', '/Jobs'],
    ['backups', '/Backups'],
    ['backup-target', '/Backups/Targets'],
    ['apps', '/Apps'],
    ['people', '/People'],
  ];
  // Settings, Updates looked at once more (Check now), so the picture shows a fresh check
  if (k.wanted('updates')) {
    await visit(page, BASE + '/Settings/Updates');
    await page.locator('button', { hasText: 'Check now' }).first().click();
    await sleep(20000);
  }

  // what a scene does in its window before the picture
  const inside = {
    'install-log': f => f.locator('summary, button', { hasText: 'The log' }).first().click(),
    'backup-target': f => f.locator('a', { hasText: NAS.name }).first().click(),
  };
  for (const [name, path] of windows) {
    if (!k.wanted(name)) { continue; }
    // a tab of its own: the home screen keeps the open windows of a tab
    const p = await newPage(browser);
    await win(p, BASE, path);
    if (inside[name]) { await inside[name](p.frameLocator('.os-window iframe').last()).catch(e => console.log('  ' + name + ': ' + e.message.split('\n')[0])); }
    await shot(p, name, { wait: 1500 });
    await p.context().close();
  }

  // the classic view (the menu of the toolkit on the left), light, as the pictures of the volumes have always been
  const CLASSIC = { viewport: { width: 1360, height: 820 }, deviceScaleFactor: 2, colorScheme: 'light' };
  if (k.wanted('volumes')) {
    const p = await newPage(browser, CLASSIC);
    await visit(p, BASE + '/Volumes');
    await shot(p, 'volumes', { wait: 1500 });
    await p.context().close();
  }
  if (k.wanted('files') || k.wanted('files-preview')) {
    const p = await newPage(browser, CLASSIC);
    await visit(p, BASE + '/Files');
    const row = name => p.locator('[data-fm-item]', { has: p.locator('.mv-fm__label', { hasText: new RegExp('^' + name.replace(/[.()]/g, '\\$&') + '$') }) });
    await p.click('[data-fm-by="apps"] [data-fm-open-volume="docs"]').catch(e => console.log('  files: ' + e.message.split('\n')[0]));
    await p.waitForTimeout(1500);
    await row('Photos').dblclick().catch(e => console.log('  files: ' + e.message.split('\n')[0]));
    await shot(p, 'files', { wait: 1500 });
    if (k.wanted('files-preview')) {
      await row('coast.jpg').dblclick().then(() => p.locator('#fm-preview[open] .mv-fm__previewimg').waitFor()).catch(e => console.log('  files-preview: ' + e.message.split('\n')[0]));
      await shot(p, 'files-preview', { wait: 2000 });
    }
    await p.context().close();
  }

  // the home screen in the light theme, and on a phone
  if (k.wanted('home-light')) {
    const p = await newPage(browser, { ...DESKTOP, colorScheme: 'light' });
    await visit(p, BASE + '/');
    await shot(p, 'home-light', { wait: 2000 });
    await p.context().close();
  }
  if (k.wanted('mobile-home')) {
    const p = await newPage(browser, PHONE);
    await visit(p, BASE + '/');
    await shot(p, 'mobile-home', { wait: 2000 });
    await p.context().close();
  }

  // the setup assistant of the menus (Settings, Setup assistant; the old /Wizard leads there too): the first start's lines, each tried again
  if (k.wanted('wizard')) {
    await visit(page, BASE + '/Setup/Resume');
    await page.evaluate(() => window.scrollTo(0, 0));
    await shot(page, 'wizard', { wait: 1500, full: true });
  }
  await page.context().close();
};

// a page of MatOS in its window on the home screen (the address #/<path> opens it), the window in front loaded
async function win(page, base, path) {
  await page.goto(base + '/');
  await page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
  await page.evaluate(p => { location.hash = '#' + p; }, path);
  await page.waitForSelector('.os-window iframe', { timeout: 20000 });
  const frame = page.frameLocator('.os-window iframe').last();
  await frame.locator('body').waitFor({ timeout: 20000 });
  await page.waitForTimeout(1500);
}

// the ids of the installed apps by their catalog id (the links of the list of the apps)
async function appIds(page, base) {
  await visit(page, base + '/Apps');
  return page.evaluate(() => {
    const ids = {};
    for (const a of document.querySelectorAll('a[href*="/Apps/Details?id="]')) {
      const id = new URL(a.href).searchParams.get('id');
      const row = a.closest('tr, li, .mat-card, article') || a;
      const text = (row.textContent || '').toLowerCase();
      for (const key of ['matdock', 'matsmtp', 'matai', 'matcad', 'matidentity', 'matdo', 'matdrive', 'uptime-kuma']) {
        const word = key === 'uptime-kuma' ? 'uptime kuma' : key;
        if (!ids[key] && new RegExp('\\b' + word + '\\b').test(text)) { ids[key] = id; }
      }
    }
    return ids;
  });
}

async function visit(page, url) {
  await page.goto(url);
  await page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
}

// the tour of the first visit of the home screen: seen once, then never again
async function dismissTour(page, base) {
  await page.goto(base + '/');
  await page.evaluate(() => {
    const token = document.querySelector('input[name="__RequestVerificationToken"]');
    return fetch('/api/home/tour', { method: 'POST', headers: token ? { RequestVerificationToken: token.value } : {} });
  }).catch(() => {});
}

// one job of MatOS finished (its log says so)
async function waitJob(page, id, sleep) {
  for (let i = 0; i < 180; i++) {
    const j = await page.evaluate(n => fetch('/api/jobs/' + n + '/log').then(r => r.json()), id).catch(() => null);
    if (j && j.finished) { console.log('    job ' + id + ': ' + j.status + (j.error ? ' ' + j.error : '')); return j; }
    await sleep(5000);
  }
  return null;
}
