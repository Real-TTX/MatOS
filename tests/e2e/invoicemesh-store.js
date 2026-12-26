// InvoiceMesh from the store of a MatOS that was just set up (run.js --first-start): the page in the store, the install, the one sign-in in the window of MatOS,
// the sample documents, what MatOS shows of it, a second person as a user. Then (node invoicemesh-store.js plain <url> <code>) the entry without MatOS: the setup code.
const { chromium } = require('playwright-core');
const fs = require('fs');
const out = process.env.SHOTS || 'shots';
fs.mkdirSync(out, { recursive: true });
let failed = 0, n = 0;
const wait = ms => new Promise(r => setTimeout(r, ms));
const is = (v, what) => { if (!v) throw new Error(what); };
async function check(name, page, fn) {
  try { await fn(); console.log('  ok    ' + name); }
  catch (e) { failed++; console.log('  FAIL  ' + name + '\n        ' + e.message.split('\n').slice(0, 4).join('\n        ') + (page ? '\n        at ' + page.url().slice(0, 160) : '')); }
  if (page) await page.screenshot({ path: `${out}/${String(++n).padStart(2, '0')}-${name.replace(/[^a-z0-9]+/gi, '-').slice(0, 60)}.png` }).catch(() => {});
}
const text = async (target, sel = 'body') => (await target.locator(sel).first().innerText()).replace(/\s+/g, ' ');

async function plain(browser, base, code) {
  const page = await (await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-DE' })).newPage();
  const fill = async c => {
    await page.fill('#Input_Code', c); await page.fill('#Input_DisplayName', 'Bea Beispiel'); await page.fill('#Input_Email', 'bea@example.com');
    await page.fill('#Input_Password', 'Quiet-Harbor-4711'); await page.fill('#Input_PasswordRepeat', 'Quiet-Harbor-4711');
    await Promise.all([page.waitForLoadState('load'), page.click('button[type=submit]')]); await wait(1500);
  };
  await check('plain: the first visit asks for the setup code', page, async () => { await page.goto(base + '/'); is(page.url().includes('/Account/Setup'), 'not on the setup page'); is(await page.locator('#Input_Code').count() === 1, 'no field for the code'); });
  await check('plain: a wrong code is refused', page, async () => { await fill('wrong'); is(page.url().includes('/Account/Setup'), 'a wrong code went through'); });
  await check('plain: the code makes the first account', page, async () => { await fill(code); is(!page.url().includes('/Account/'), 'the code does not work: ' + await text(page)); is((await text(page)).includes('Administrator'), 'not the administrator'); });
}

async function store(browser, base) {
  const ctx = await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-DE' });
  const page = await ctx.newPage(); page.setDefaultTimeout(30000);
  const errors = []; page.on('pageerror', e => errors.push(page.url() + ': ' + e.message));
  const signIn = async (p, user, password) => {
    await p.goto(base + '/Account/Login'); await p.waitForLoadState('load');
    console.log('        the sign-in is at ' + new URL(p.url()).origin);
    await p.locator('input[type=email], input[name*="user" i], input[name*="mail" i]').first().fill(user);
    await p.locator('input[type=password]').first().fill(password);
    await Promise.all([p.waitForURL(u => u.origin === new URL(base).origin && !u.pathname.startsWith('/Account/')), p.locator('button[type=submit]').first().click()]);
  };
  await check('MatOS signs in through MatIdentity', page, () => signIn(page, 'anna@example.com', 'blue-river-42'));
  await check('the store finds InvoiceMesh', page, async () => { await page.goto(base + '/Store?q=InvoiceMesh'); is(await page.locator('a[href*="id=invoicemesh"]').count() > 0, 'not in the store'); });
  await check('the category Finance has it', page, async () => { await page.goto(base + '/Store?category=Finance'); is(await page.locator('a[href*="id=invoicemesh"]').count() > 0, 'not in Finance'); });
  await check('its page: icon, five pictures, Beta', page, async () => {
    await page.goto(base + '/Store/Install?id=invoicemesh', { waitUntil: 'networkidle' });
    for (const i of await page.locator('img[src*="/img/store/invoicemesh/"]').all()) await i.scrollIntoViewIfNeeded().catch(() => {});
    await wait(1000);
    const pictures = await page.evaluate(() => [...document.images].filter(i => i.src.includes('/invoicemesh')).map(i => [i.src.split('/').pop().split('?')[0], i.naturalWidth]));
    console.log('        pictures ' + JSON.stringify(pictures)); is(new Set(pictures.filter(p => p[1] > 0).map(p => p[0])).size >= 6, 'pictures are missing');
    is(/Beta/.test(await text(page)), 'no Beta');
    await page.screenshot({ path: out + '/store-page.png', fullPage: true });
  });
  await check('it installs with one click', page, async () => {
    await page.goto(base + '/Store/Install?id=invoicemesh');
    await Promise.all([page.waitForURL(/\/Jobs\//), page.locator('header button.mv-storepage__install').click()]);
    const id = new URL(page.url()).searchParams.get('id');
    for (const end = Date.now() + 8 * 60000; ;) {
      const job = await page.evaluate(async i => (await fetch('/api/jobs/' + i + '/log', { headers: { Accept: 'application/json' } })).json(), id);
      if (job.finished) { fs.writeFileSync(out + '/install.log', job.text); is(job.status === 'Succeeded', 'the job ' + job.status + ': ' + job.text.split('\n').filter(Boolean).slice(-5).join(' | ')); break; }
      is(Date.now() < end, 'the install takes more than 8 minutes'); await wait(2000);
    }
  });
  let id = null, url = null;
  await check('it opens in the window of MatOS, signed in without a password', page, async () => {
    await page.goto(base + '/Store/Install?id=invoicemesh');
    id = new URL(await page.locator('a[href*="/Apps/Open?id="]').first().getAttribute('href'), base).searchParams.get('id');
    await wait(8000); // the bindings are made right after the install
    // as the icon on the home screen does it: the launcher of the app, not its sign-in
    await page.goto(base + '/', { waitUntil: 'networkidle' });
    const links = await page.locator('a[href*="/Apps/Open?id=' + id + '"]').evaluateAll(l => [...new Set(l.map(x => x.getAttribute('href')))]); console.log('        the home screen opens ' + JSON.stringify(links));
    await page.goto(base + (links[0] || '/Apps/Open?id=' + id + '&path=%2F'), { waitUntil: 'load' });
    url = await page.locator('[data-window-tab]').getAttribute('data-window-tab'); console.log('        address ' + url);
    is(await page.locator('#app-frame').count() === 1, 'not in the window: ' + await text(page, '.mv-appview'));
    const frame = page.frameLocator('#app-frame');
    await frame.locator('.mat-main, main').first().waitFor({ timeout: 45000 });
    const t = await text(frame); is(/Anna/.test(t) && /Administrator/.test(t), 'not signed in as the administrator: ' + t.slice(0, 300));
  });
  const app = await ctx.newPage(); app.setDefaultTimeout(30000);
  const origin = url ? new URL(url).origin : null;
  await check('in a tab of its own it is signed in as well', app, async () => { await app.goto(origin + '/Invoices'); await app.waitForLoadState('load'); is(new URL(app.url()).origin === origin && !app.url().includes('/Account/'), 'at ' + app.url()); });
  await check('the sample documents are read, the scan too', app, async () => {
    await app.goto(origin + '/');
    await Promise.all([app.waitForLoadState('load'), app.click('button:has-text("Beispielbelege anlegen")')]); await wait(1500);
    for (let i = 0; i < 50; i++) { await app.goto(origin + '/Invoices?view=waiting'); if (!await app.locator('#invoice-table a').count()) break; await wait(1500); }
    await app.goto(origin + '/Invoices'); const t = await text(app, 'main');
    for (const s of ['RE-2026-0815', 'FA-2026-117', 'CN-9001', '2026-10477', 'BD-3391']) is(t.includes(s), 'the list lacks ' + s);
  });
  await check('its settings show MatIdentity as connected', app, async () => { await app.goto(origin + '/Admin/Connections'); const t = await text(app, 'main'); console.log('        ' + t.slice(0, 300)); is(/MatIdentity/.test(t), 'no MatIdentity'); });
  await check('MatOS shows its page', page, async () => { await page.goto(base + '/Apps/Details?id=' + id, { waitUntil: 'networkidle' }); console.log('        ' + (await text(page, 'main')).slice(0, 500)); });
  await check('MatOS manages it through its API', page, async () => { await page.goto(base + '/Apps/Manage?id=' + id, { waitUntil: 'networkidle' }); const t = await text(page, 'main'); console.log('        ' + t.slice(0, 500)); is(/Documents|Belege/.test(t), 'no tiles'); });
  await check('the home screen has it', page, async () => { await page.goto(base + '/', { waitUntil: 'networkidle' }); is((await page.locator('body').innerHTML()).includes('InvoiceMesh'), 'not on the home screen'); });
  await check('a second person is made and given InvoiceMesh', page, async () => {
    await page.goto(base + '/People/Edit'); await page.fill('#Input_DisplayName', 'Ben Beispiel'); await page.fill('#Input_UserName', 'ben'); await page.fill('#Input_Email', 'ben@example.com');
    await page.check('#password-start'); await page.fill('#Input_Password', 'Quiet-Harbor-4711'); await page.fill('#Input_ConfirmPassword', 'Quiet-Harbor-4711');
    await Promise.all([page.waitForURL(/\/People\/Person\?id=.*tab=apps/), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
    const person = page.url();
    for (const name of ['MatOS', 'InvoiceMesh']) {
      await page.goto(person);
      const give = page.locator('table.mat-table tbody tr', { hasText: name }).locator('a[href*="/People/Access"]').first();
      await Promise.all([page.waitForURL(/\/People\/Access/), give.click()]);
      if (!await page.isChecked('#access-given')) await page.click('label.mat-switch:has(#access-given)');
      if (await page.locator('#access-role').count()) { const roles = await page.locator('#access-role option').evaluateAll(o => o.map(x => x.value)); console.log('        roles of ' + name + ': ' + roles.join(', ')); if (roles.includes('user')) await page.selectOption('#access-role', 'user'); }
      await Promise.all([page.waitForURL(u => u.pathname !== '/People/Access'), page.click('form.mat-form button[type=submit]:not([formnovalidate])')]);
    }
  });
  const ben = await (await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-DE' })).newPage(); ben.setDefaultTimeout(30000);
  await check('the second person signs in once and is a user there', ben, async () => {
    await signIn(ben, 'ben', 'Quiet-Harbor-4711'); await ben.goto(origin + '/Account/Login'); await ben.waitForLoadState('load'); await wait(1500);
    const t = await text(ben); is(new URL(ben.url()).origin === origin && /Ben/.test(t), 'not signed in: ' + ben.url().split('?')[0] + ' ' + t.slice(0, 200)); is(!/Administrator/.test(t), 'an administrator');
  });
  await check('signing out ends both', app, async () => {
    const refused = []; app.on('console', m => { if (m.type() === 'error') refused.push(m.text()); });
    await app.goto(origin + '/'); await app.waitForLoadState('load'); is(!app.url().includes('/Account/'), 'was not signed in');
    await app.evaluate(() => [...document.querySelectorAll('form[action*="Logout"]')][0].requestSubmit()); await wait(6000);
    console.log('        after signing out at ' + app.url().split('?')[0] + ' ' + (await text(app)).slice(0, 160) + (refused.length ? ' | the browser says ' + refused.join(' ').slice(0, 300) : ''));
    await app.screenshot({ path: out + '/signed-out.png' });
    is(!refused.some(r => /form-action|Content Security Policy/i.test(r)), 'the browser refused the way to MatIdentity');
    await app.goto(origin + '/'); await app.waitForLoadState('load'); await wait(1500);
    is(app.url().startsWith(origin) ? app.url().includes('/Account/') : await app.locator('input[type=password]').count() > 0, 'still signed in at ' + app.url().split('?')[0]);
  });
  await check('no script errors in MatOS', null, async () => is(!errors.length, errors.slice(0, 3).join(' | ')));
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  const [mode, base, code] = process.argv.slice(2);
  try { mode === 'plain' ? await plain(browser, base, code) : await store(browser, base); } finally { await browser.close(); }
  console.log(failed ? failed + ' failed' : 'all passed'); process.exit(failed ? 1 : 0);
})();
