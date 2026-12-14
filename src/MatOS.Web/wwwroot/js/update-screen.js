/* MatOS: the update screen (Pages/Shared/_UpdateScreen.cshtml, docs/ARCHITECTURE.md "The update screen"). Plain JavaScript, no build step.

   While MatOS updates itself, the updates of this computer are installed, or the computer restarts, every signed-in page covers the whole screen with a modal
   dialog (nothing underneath can be used): what is updated, the progress bar, the steps and the current one in plain words. GET /api/updates/screen says so;
   it is asked every 15 seconds, every 2 while an update runs, and at once when the tab is seen again or a page loads in a window (mv-update-check).
   - A page in a window of the home screen draws none: the home screen behind it covers its windows too.
   - MatOS (or the whole computer) restarts in the middle: the page keeps asking while nobody answers and says it waits; the update it watched is kept in
     sessionStorage, so a reload waits too.
   - The end: a success says so and unlocks by itself (a new MatOS: the page loads again, into it); a failure says what happened, links to it (an
     administrator: the log or Settings, Updates; on the home screen in a window) and unlocks with Close. Only a page that watched the update tells its end.
   - Stuck: nothing moves for too long (the same step for STUCK_RUN), or MatOS does not answer for longer than a restart takes (STUCK_AWAY by kind). The update
     has often ended by then and only the way back is missing. The screen says so and offers Reload and Close (and Settings, Updates while MatOS answers);
     it keeps asking, so a step that moves again, or an end, takes over. Close leaves this state alone until something changes. */
(function () {
  'use strict';

  try { if (window.top !== window.self && window.top.location.origin === location.origin) { return; } } catch (e) { /* framed by someone else */ }
  var box = document.querySelector('[data-update-screen]');
  if (!box || typeof box.showModal !== 'function') { return; }

  var URL_SCREEN = '/api/updates/screen';
  var KEY = 'matos.update.watching';
  var IDLE = 15000;
  var BUSY = 2000;
  var AWAY = 3000;
  var OK_SHOWN = 2500;
  // Minutes without any change before the screen says it is stuck: an update that moves changes its step within minutes; MatOS (and Docker with the updates
  // of this computer, the whole computer with a restart) is back within a few. data-us-stuck-ms (tests) sets one time for all.
  var MIN = 60000;
  var forced = parseInt(box.getAttribute('data-us-stuck-ms') || '', 10);
  var STUCK_RUN = forced > 0 ? forced : 20 * MIN;
  var STUCK_AWAY = forced > 0 ? { matos: forced, host: forced, restart: forced } : { matos: 10 * MIN, host: 15 * MIN, restart: 20 * MIN };
  var $ = function (sel) { return box.querySelector(sel); };
  var title = $('[data-us-title]');
  var bar = $('[data-us-bar]');
  var fill = $('[data-us-fill]');
  var stepEl = $('[data-us-step]');
  var list = $('[data-us-steps]');
  var note = $('[data-us-note]');
  var actions = $('[data-us-actions]');
  var link = $('[data-us-link]');
  var closeBtn = $('[data-us-close]');
  var reloadBtn = $('[data-us-reload]');
  var homeScreen = box.classList.contains('os-update');
  var timer = null;
  var ending = false;   // the end is shown: Close (or the time of a success) unlocks
  var shown = null;     // what is shown now ('run:<title>|<step>|<percent>', 'away:<kind>') and since when: the measure of stuck
  var since = 0;
  var stuck = false;    // the stuck state is shown
  var dismissed = null; // the state the person closed while stuck: not shown again until it changes
  var watching = read();

  function read() {
    try {
      var w = JSON.parse(sessionStorage.getItem(KEY) || 'null');
      return w && typeof w.kind === 'string' ? w : null;
    } catch (e) { return null; }
  }
  function keep(w) {
    watching = w;
    try { if (w) { sessionStorage.setItem(KEY, JSON.stringify(w)); } else { sessionStorage.removeItem(KEY); } } catch (e) { /* private mode */ }
  }

  function lock() {
    if (!box.open) { box.showModal(); }
  }
  function unlock() {
    ending = false;
    stuck = false;
    shown = null;
    keep(null);
    if (box.open) { box.close(); }
  }

  // Close while stuck: this state stays closed (the page can be used); a change, or a new update, locks again.
  function dismiss() {
    dismissed = shown;
    stuck = false;
    keep(null);
    if (box.open) { box.close(); }
  }

  // What is shown changes: the clock of stuck starts again. True when it is the state the person closed.
  function seen(sig) {
    if (sig !== shown) { shown = sig; since = Date.now(); stuck = false; }
    if (dismissed !== null && dismissed !== sig) { dismissed = null; }
    return dismissed === sig;
  }

  // Escape does not take the screen away while an update runs; the browser may close it anyway (a second Escape): it comes back at once.
  box.addEventListener('cancel', function (e) {
    if (stuck) { e.preventDefault(); dismiss(); return; }
    if (!ending) { e.preventDefault(); }
  });
  box.addEventListener('close', function () {
    if (ending) { ending = false; keep(null); return; }
    if (watching) { setTimeout(function () { if (watching && !box.open) { box.showModal(); } }, 0); }
  });
  closeBtn.addEventListener('click', function () { if (stuck) { dismiss(); } else { unlock(); } });
  reloadBtn.addEventListener('click', function () { location.reload(); });
  // The link of what happened: on the home screen it opens in a window (js/os.js closes this dialog as it does); elsewhere the tab goes there.
  link.addEventListener('click', function () {
    if (stuck) { dismissed = shown; stuck = false; }
    ending = true;
  });

  function icon(which) {
    Array.prototype.forEach.call(box.querySelectorAll('[data-us-icon]'), function (el) { el.hidden = el.getAttribute('data-us-icon') !== which; });
  }

  function progress(percent) {
    var unknown = bar.getAttribute('data-us-unknown');
    if (typeof percent !== 'number') {
      bar.classList.add(unknown);
      bar.removeAttribute('aria-valuenow');
      bar.setAttribute('aria-valuetext', 'In progress');
      return;
    }
    var p = Math.max(0, Math.min(100, Math.round(percent)));
    bar.classList.remove(unknown);
    bar.setAttribute('aria-valuenow', String(p));
    bar.setAttribute('aria-valuetext', p + ' %');
    fill.style.setProperty('--mat-meter', p + '%');
  }

  function steps(items) {
    var cls = list.getAttribute('data-us-step-class');
    list.textContent = '';
    items.forEach(function (s) {
      var li = document.createElement('li');
      li.className = cls;
      li.setAttribute('data-step', s.id);
      li.setAttribute('data-state', s.state);
      if (s.state === 'running') { li.setAttribute('aria-current', 'step'); }
      li.textContent = s.label;
      list.appendChild(li);
    });
  }

  // One step running, the ones before it done (MatOS restarts: its step "restart").
  function running(id) {
    var lis = Array.prototype.slice.call(list.children);
    var at = lis.map(function (li) { return li.getAttribute('data-step'); }).indexOf(id);
    if (at < 0) { return; }
    lis.forEach(function (li, i) {
      li.setAttribute('data-state', i < at ? 'done' : i === at ? 'running' : 'pending');
      if (i === at) { li.setAttribute('aria-current', 'step'); } else { li.removeAttribute('aria-current'); }
    });
  }

  function draw(v) {
    ending = false;
    box.setAttribute('data-state', 'run');
    icon('run');
    title.textContent = v.title || 'Updating';
    stepEl.textContent = v.step || '';
    progress(v.percent);
    steps(v.steps || []);
    note.textContent = v.note || '';
    actions.hidden = true;
    lock();
  }

  // Too long without a change (away: MatOS does not answer). The update is not stopped: the page only stops pretending that it waits for something that comes.
  function drawStuck(away, kind) {
    stuck = true;
    ending = false;
    box.setAttribute('data-state', 'stuck');
    icon(away ? 'error' : 'run');
    var minutes = Math.max(1, Math.round((Date.now() - since) / MIN));
    var time = minutes === 1 ? '1 minute' : minutes + ' minutes';
    if (away) {
      title.textContent = 'MatOS does not answer';
      stepEl.textContent = (kind === 'restart' ? 'The computer has not come back for ' + time + '. '
        : 'MatOS has not answered for ' + time + '. The update has probably finished already and only MatOS did not come back. ')
        + 'Reload the page. If MatOS still does not answer, restart the computer: the update is not lost.';
    } else {
      title.textContent = 'This takes longer than it should';
      stepEl.textContent = 'Nothing has changed for ' + time + '. The update goes on in the background: you can close this and look in Settings, Updates.';
    }
    note.textContent = '';
    progress(null);
    link.hidden = away;
    if (!away) {
      link.setAttribute('href', '/Settings/Updates');
      if (homeScreen) { link.setAttribute('data-window', '/Settings/Updates'); link.setAttribute('data-title', 'Updates'); }
    }
    reloadBtn.hidden = false;
    actions.hidden = false;
    lock();
  }

  // Nobody answers: MatOS restarts (its own update, Docker with the updates, the whole computer). The screen says it waits.
  function drawAway(kind) {
    box.setAttribute('data-state', 'away');
    icon('run');
    // (a space that does not break: the dots never stand alone on a line)
    stepEl.textContent = kind === 'restart' ? 'The computer is restarting. Waiting for it to come back …'
      : kind === 'host' ? 'Docker restarts with the updates. Waiting for MatOS to answer again …'
        : 'MatOS is restarting. Waiting for the new version to answer …';
    if (kind === 'matos') { running('restart'); }
    if (kind === 'restart') { running('back'); }
    progress(null);
    actions.hidden = true;
    lock();
  }

  function drawEnd(end) {
    ending = true;
    box.setAttribute('data-state', end.success ? 'ok' : 'error');
    icon(end.success ? 'ok' : 'error');
    title.textContent = end.title;
    stepEl.textContent = end.message || '';
    note.textContent = '';
    if (end.success) {
      progress(100);
      Array.prototype.forEach.call(list.children, function (li) { li.setAttribute('data-state', 'done'); li.removeAttribute('aria-current'); });
    } else {
      bar.classList.remove(bar.getAttribute('data-us-unknown'));
      // the step it stopped at
      Array.prototype.forEach.call(list.children, function (li) { if (li.getAttribute('data-state') === 'running') { li.setAttribute('data-state', 'failed'); } });
    }
    reloadBtn.hidden = true;
    stuck = false;
    var show = !end.success && typeof end.link === 'string' && end.link.charAt(0) === '/' && end.link.charAt(1) !== '/';
    link.hidden = !show;
    if (show) {
      link.setAttribute('href', end.link);
      if (homeScreen) {
        link.setAttribute('data-window', end.link);
        link.setAttribute('data-title', end.link.indexOf('/Jobs') === 0 ? 'Activity' : 'Updates');
      }
    }
    actions.hidden = false;
    lock();
    closeBtn.focus();
    if (end.success) {
      var wasMatOS = end.kind === 'matos';
      setTimeout(function () {
        if (!ending) { return; }
        keep(null);
        // A new MatOS: the page loads again, into it (the home screen brings its windows back).
        if (wasMatOS) { location.reload(); } else { unlock(); }
      }, OK_SHOWN);
    }
  }

  function later(ms) {
    clearTimeout(timer);
    timer = setTimeout(ask, ms);
  }

  function ask() {
    clearTimeout(timer);
    if (document.hidden && !watching) { return; }
    fetch(URL_SCREEN, { credentials: 'same-origin', cache: 'no-store', headers: { 'Accept': 'application/json' } })
      .then(function (r) {
        if (r.redirected || r.status === 401 || r.status === 403) { return 'signed-out'; }
        if (!r.ok) { throw new Error(String(r.status)); }
        return r.json();
      })
      .then(function (v) {
        if (v === 'signed-out') {
          // Back, but the session did not survive: the page goes to the sign-in.
          if (watching) { keep(null); location.reload(); }
          return;
        }
        if (v.active) {
          if (seen('run:' + v.title + '|' + v.step + '|' + v.percent)) { later(BUSY); return; }
          keep({ kind: v.kind });
          if (Date.now() - since >= STUCK_RUN) { if (!stuck) { drawStuck(false, v.kind); } } else { draw(v); }
          later(BUSY);
          return;
        }
        shown = null;
        stuck = false;
        dismissed = null;
        if (ending) { later(IDLE); return; }
        if (watching) {
          var end = v.ended && v.ended.kind === watching.kind ? v.ended : null;
          if (end) { drawEnd(end); } else { unlock(); }
        }
        later(IDLE);
      })
      .catch(function () {
        if (watching && !ending) {
          var kind = watching.kind;
          if (seen('away:' + kind)) { later(AWAY); return; }
          if (Date.now() - since >= (STUCK_AWAY[kind] || STUCK_AWAY.matos)) { if (!stuck) { drawStuck(true, kind); } } else { drawAway(kind); }
          later(AWAY);
        } else { later(IDLE); }
      });
  }

  document.addEventListener('visibilitychange', function () { if (!document.hidden) { ask(); } });
  // A page that loaded in one of the windows (an update may just have been started there): look now. Only from this origin.
  window.addEventListener('message', function (e) {
    if (e.origin === location.origin && e.data && e.data.type === 'mv-update-check' && !box.open) { later(300); }
  });
  // A page that watched an update before a reload asks at once; others a moment after they are drawn.
  later(watching ? 0 : 800);
})();
