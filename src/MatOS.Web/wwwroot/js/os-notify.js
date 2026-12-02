/* MatOS: the notification center of the home screen (Pages/Shared/_Launcher.cshtml #os-notify, css/os-notify.css; docs/ARCHITECTURE.md "Notifications").
   Plain JavaScript, no build step. It loads after js/os.js and keeps to the notifications, so the rest of the home screen stays in os.js.

   THE BELL. The bell of the status bar (data-os-notify) opens a panel that slides in from the right below the status bar; on a phone (no status bar) it is a
   sheet that fills the screen, opened by the tile of the panel MatOS or by pulling down from the top edge, closed by its X, Escape, Back, a swipe up on its
   grip and a click beside it. The number on the bell (and on the app MatOS) is GET /api/notifications: every 30 seconds while the tab is seen, when it is seen
   again, after a page loaded in a window (os.js calls MatOSNotify.bell()) and after every change made here. The home screen never reloads for it.

   THE LIST. Grouped by the app that raised them (MatOS, an app), newest first, with the app's icon and a time in words. A group of more than one is a stack
   that a tap opens (Show less closes it again). A card:
   - a tap opens its link (a window for a path of MatOS, a new tab for an address) and marks it read;
   - a swipe to the right marks it read (or unread again); a swipe to the left shows Delete, a long swipe deletes at once (on a stack: the whole group);
   - without gestures: the buttons on the card (shown on hover and focus), and the keys: Delete or Backspace deletes, R reads or unreads, the arrows move
     from card to card, Escape closes the panel.
   Clear all, Clear (a group) and Mark all as read are on top. Every delete shows a toast with Undo (POST /api/notifications/restore with the ids the clear
   named): nothing asks first. All and Unread filter the list. A finger that moves less than a few pixels is a tap; a move that is mostly vertical scrolls.
   prefers-reduced-motion drops the slides (the CSS) and the fly-out. */
(function () {
  'use strict';

  var panel = document.getElementById('os-notify');
  if (!panel) { return; }
  // the home screen inside one of its own windows is not a second desktop (js/os.js does the same)
  try { if (window.top !== window.self && window.top.location.origin === location.origin) { return; } } catch (e) { /* framed by someone else */ }

  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var sheet = $('[data-os-notify-sheet]', panel);
  var listEl = $('[data-os-notify-list]', panel);
  var emptyEl = $('[data-os-notify-empty]', panel);
  var toastEl = $('[data-os-notify-toast]', panel);
  var toastText = $('[data-os-notify-toast-text]', panel);
  var liveEl = $('[data-os-notify-live]', panel);
  var reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
  var phone = window.matchMedia('(max-width: 700px)');
  var API = '/api/notifications';

  var items = [];        // the last list the server gave (newest first)
  var unread = 0;
  var show = 'all';      // the filter: all or unread
  var expanded = {};     // the groups a tap has opened (by source), while this page lives
  var loaded = false;
  var from = null;       // what had the focus before the panel opened
  var popping = false;   // the step of the history the panel took itself away
  var undo = null;       // { ids, timer }

  // ------------------------------------------------------------------ the server

  function token() {
    var t = $('input[name="__RequestVerificationToken"]');
    return t ? t.value : '';
  }
  // The changes go one after the other (a swipe and a tap follow each other fast, and the database takes one write at a time); one that did not work
  // brings the list of the server back, so the panel never shows what is not so.
  var queue = Promise.resolve();
  function post(url, method, body) {
    var sent = queue.then(function () {
      return fetch(url, {
        method: method || 'POST',
        credentials: 'same-origin',
        headers: body ? { 'Content-Type': 'application/json', 'RequestVerificationToken': token(), 'Accept': 'application/json' } : { 'RequestVerificationToken': token(), 'Accept': 'application/json' },
        body: body ? JSON.stringify(body) : undefined,
      });
    }).then(function (r) { return r.ok && !r.redirected ? r.json() : null; })
      .catch(function () { return null; })
      .then(function (answer) {
        if (answer && typeof answer.unread === 'number') { paintCount(answer.unread); } else { load(); }
        return answer;
      });
    queue = sent;
    return sent;
  }

  // ------------------------------------------------------------------ the bell

  var bellTimer = null;
  function bell() {
    if (document.hidden) { return; }
    clearTimeout(bellTimer);
    bellTimer = setTimeout(load, 300);
  }
  // One look: the number, and the list when the panel is open (it is only fetched for the panel).
  function load() {
    var open = isOpen();
    return fetch(API + '?limit=' + (open ? 100 : 1), { credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
      .then(function (r) { return r.ok && !r.redirected ? r.json() : null; })
      .then(function (answer) {
        if (!answer || typeof answer.unread !== 'number') { return; }
        paintCount(answer.unread);
        if (open && Array.isArray(answer.items)) {
          items = answer.items;
          loaded = true;
          render();
        }
      }).catch(function () { /* the next look */ });
  }
  function paintCount(n) {
    unread = n;
    $$('[data-os-bell-count]').forEach(function (count) {
      count.textContent = n > 99 ? '99+' : String(n);
      count.hidden = n === 0;
    });
    var label = n === 0 ? 'Notifications' : 'Notifications, ' + n + ' unread';
    $$('[data-os-bell]').forEach(function (b) { b.setAttribute('aria-label', label); b.setAttribute('title', label); });
    $$('[data-os-center]').forEach(function (b) { b.setAttribute('aria-label', n === 0 ? 'MatOS' : 'MatOS, ' + n + ' unread notifications'); });
    var readAll = $('[data-os-notify-readall]', panel);
    if (readAll) { readAll.disabled = n === 0; }
  }
  setInterval(function () { bell(); }, 30000);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) { bell(); } });

  // ------------------------------------------------------------------ drawing the list

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; });
  }
  function icon(name) {
    return '<svg class="mat-icon" aria-hidden="true" focusable="false"><use href="#mat-i-' + name + '"></use></svg>';
  }
  // the hue of an app without an icon: the same as the tag helper app-icon (AppIconTagHelper.Hue)
  function hue(name) {
    var h = 17;
    for (var i = 0; i < name.length; i++) { h = (Math.imul(h, 31) + name.charCodeAt(i)) | 0; }
    return Math.abs(h % 12);
  }
  function initials(name) {
    var parts = String(name || '').split(/[ \-_]+/).filter(Boolean);
    if (!parts.length) { return '?'; }
    return (parts.length === 1 ? parts[0].slice(0, 2) : parts[0].charAt(0) + parts[1].charAt(0)).toUpperCase();
  }
  function appIcon(n) {
    if (n.icon) { return '<span class="mv-appicon os-notify__icon" aria-hidden="true"><img src="' + esc(n.icon) + '" alt="" loading="lazy" /></span>'; }
    return '<span class="mv-appicon os-notify__icon mv-hue-' + hue(n.source || '') + '" aria-hidden="true">' + esc(initials(n.source)) + '</span>';
  }
  var SEVERITY = { error: ['x-circle', 'Error'], warning: ['alert', 'Warning'], success: ['check-circle', 'Done'] };

  // a time in words, like a phone: now, 5 min, 3 h, Yesterday, the weekday within a week, else the date
  function when(iso) {
    var t = new Date(iso);
    if (isNaN(t)) { return ''; }
    var now = new Date();
    var s = (now - t) / 1000;
    if (s < 60) { return 'now'; }
    if (s < 3600) { return Math.floor(s / 60) + ' min'; }
    var day = new Date(now.getFullYear(), now.getMonth(), now.getDate());
    if (t >= day) { return Math.floor(s / 3600) + ' h'; }
    if (t >= new Date(day.getTime() - 86400000)) { return 'Yesterday'; }
    if (t >= new Date(day.getTime() - 6 * 86400000)) { return t.toLocaleDateString(undefined, { weekday: 'long' }); }
    return t.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: t.getFullYear() === now.getFullYear() ? undefined : 'numeric' });
  }
  function ownPath(link) { return typeof link === 'string' && link.charAt(0) === '/' && link.charAt(1) !== '/' && link.charAt(1) !== '\\'; }

  function shown() { return show === 'unread' ? items.filter(function (n) { return !n.read; }) : items; }
  function groups() {
    var out = [], by = {};
    shown().forEach(function (n) {
      var key = n.app || n.source || '';
      if (!by[key]) { by[key] = { key: key, name: n.source || key, items: [] }; out.push(by[key]); }
      by[key].items.push(n);
    });
    return out;
  }

  function card(n, g, stacked) {
    var sev = SEVERITY[n.severity];
    var title = esc(n.title);
    var main;
    var inner = '<span class="os-notify__lead">' + appIcon(n) + (sev ? '<span class="os-notify__sev os-notify__sev--' + esc(n.severity) + '" role="img" aria-label="' + sev[1] + '">' + icon(sev[0]) + '</span>' : '') + '</span>' +
      '<span class="os-notify__body"><span class="os-notify__title">' + title + (n.read ? '' : '<span class="mat-sr-only">, unread</span>') + '</span>' +
      (n.text ? '<span class="os-notify__text">' + esc(n.text) + '</span>' : '') +
      (n.count > 1 || n.resolved ? '<span class="os-notify__meta">' + (n.count > 1 ? n.count + ' times' : '') + (n.count > 1 && n.resolved ? ' · ' : '') + (n.resolved ? 'Resolved' : '') + '</span>' : '') +
      (stacked ? '<span class="os-notify__meta os-notify__meta--more">' + (g.items.length - 1) + ' more from ' + esc(g.name) + '</span>' : '') +
      '</span>' +
      '<time class="os-notify__time" datetime="' + esc(n.at) + '">' + esc(when(n.at)) + '</time>';
    if (stacked) {
      main = '<button type="button" class="os-notify__main" data-os-notify-toggle aria-expanded="false">' + inner + '</button>';
    } else if (n.link && ownPath(n.link)) {
      main = '<a class="os-notify__main" href="' + esc(n.link) + '" data-window="' + esc(n.link) + '" data-title="' + esc(n.source) + '" data-os-notify-open>' + inner + '</a>';
    } else if (n.link) {
      main = '<a class="os-notify__main" href="' + esc(n.link) + '" target="_blank" rel="noopener" data-os-notify-open>' + inner + '</a>';
    } else {
      main = '<button type="button" class="os-notify__main" data-os-notify-open>' + inner + '</button>';
    }
    var readWord = stacked ? 'Read all' : n.read ? 'Unread' : 'Read';
    var delWord = stacked ? 'Clear' : 'Delete';
    return '<li class="os-notify__card' + (n.read ? '' : ' is-unread') + (stacked ? ' is-stack' : '') + '" data-os-notify-id="' + n.id + '" data-os-notify-source="' + esc(g.key) + '">' +
      // what a swipe shows beside the card (a pointer's duplicates of the buttons below, so hidden from the keys and screen readers)
      '<div class="os-notify__under" aria-hidden="true">' +
        '<button type="button" class="os-notify__act os-notify__act--read" tabindex="-1" data-os-notify-read>' + icon(n.read && !stacked ? 'circle' : 'check') + '<span>' + readWord + '</span></button>' +
        '<button type="button" class="os-notify__act os-notify__act--delete" tabindex="-1" data-os-notify-delete>' + icon('trash') + '<span>' + delWord + '</span></button>' +
      '</div>' +
      '<div class="os-notify__face">' + main +
        '<span class="os-notify__acts">' +
          '<button type="button" class="os-notify__btn" data-os-notify-read aria-label="' + (stacked ? 'Mark the notifications of ' + esc(g.name) + ' as read' : (n.read ? 'Mark ' + title + ' as unread' : 'Mark ' + title + ' as read')) + '" title="' + (stacked ? 'Mark all as read' : n.read ? 'Mark as unread' : 'Mark as read') + '">' + icon(n.read && !stacked ? 'circle' : 'check') + '</button>' +
          '<button type="button" class="os-notify__btn" data-os-notify-delete aria-label="' + (stacked ? 'Clear the notifications of ' + esc(g.name) : 'Delete ' + title) + '" title="' + (stacked ? 'Clear' : 'Delete') + '">' + icon('x') + '</button>' +
        '</span>' +
      '</div>' +
    '</li>';
  }

  function render() {
    if (!listEl) { return; }
    var focusId = document.activeElement && document.activeElement.closest && panel.contains(document.activeElement) && document.activeElement.closest('[data-os-notify-id]');
    focusId = focusId ? focusId.getAttribute('data-os-notify-id') : null;
    var all = groups();
    var html = all.map(function (g) {
      var stacked = g.items.length > 1 && !expanded[g.key];
      var unreadHere = g.items.filter(function (n) { return !n.read; }).length;
      return '<section class="os-notify__group' + (stacked ? ' is-stacked' : '') + '" data-os-notify-group="' + esc(g.key) + '" aria-label="' + esc(g.name) + '">' +
        '<div class="os-notify__ghead">' +
          '<h3 class="os-notify__gname">' + esc(g.name) + (unreadHere ? '<span class="os-notify__gcount">' + unreadHere + ' new</span>' : '') + '</h3>' +
          (g.items.length > 1 ? '<button type="button" class="os-notify__gbtn" data-os-notify-toggle aria-expanded="' + (stacked ? 'false' : 'true') + '">' +
            (stacked ? icon('chevron-down') + '<span>' + g.items.length + '</span>' : icon('chevron-up') + '<span>Show less</span>') + '</button>' : '') +
          '<button type="button" class="os-notify__gbtn os-notify__gbtn--icon" data-os-notify-clear-group aria-label="Clear the notifications of ' + esc(g.name) + '" title="Clear">' + icon('x') + '</button>' +
        '</div>' +
        '<ul class="os-notify__cards">' + (stacked ? card(g.items[0], g, true) : g.items.map(function (n) { return card(n, g, false); }).join('')) + '</ul>' +
        (stacked ? '<div class="os-notify__stack" aria-hidden="true"><span></span>' + (g.items.length > 2 ? '<span></span>' : '') + '</div>' : '') +
      '</section>';
    }).join('');
    listEl.innerHTML = html;
    listEl.hidden = !all.length;
    if (emptyEl) {
      emptyEl.hidden = !loaded || all.length > 0;
      var t = $('[data-os-notify-empty-title]', emptyEl), p = $('[data-os-notify-empty-text]', emptyEl);
      if (t) { t.textContent = show === 'unread' && items.length ? 'No unread notifications' : 'No notifications'; }
      if (p) { p.textContent = show === 'unread' && items.length ? 'Everything is read. All shows the rest.' : 'You are all caught up. MatOS and your apps tell you here what they have for you.'; }
    }
    var clearAll = $('[data-os-notify-clearall]', panel);
    if (clearAll) { clearAll.disabled = items.length === 0; }
    var loading = $('[data-os-notify-loading]', panel);
    if (loading) { loading.hidden = loaded; }
    if (focusId) {
      var again = $('[data-os-notify-id="' + focusId + '"] .os-notify__main', listEl);
      if (again) { again.focus({ preventScroll: true }); }
    }
  }

  function say(text) { if (liveEl) { liveEl.textContent = ''; setTimeout(function () { liveEl.textContent = text; }, 30); } }

  // ------------------------------------------------------------------ what can be done

  function findItem(id) { return items.filter(function (n) { return String(n.id) === String(id); })[0] || null; }
  function groupItems(source) { return items.filter(function (n) { return (n.app || n.source || '') === source; }); }

  function toggleRead(id) {
    var n = findItem(id);
    if (!n) { return; }
    n.read = !n.read;
    paintCount(Math.max(0, unread + (n.read ? -1 : 1)));
    render();
    say(n.read ? 'Marked as read' : 'Marked as unread');
    post(API + '/' + n.id + '/' + (n.read ? 'read' : 'unread'));
  }
  function readGroup(source) {
    var changed = groupItems(source).filter(function (n) { return !n.read; });
    changed.forEach(function (n) { n.read = true; });
    paintCount(Math.max(0, unread - changed.length));
    render();
    say(changed.length ? changed.length + ' marked as read' : 'Everything was read already');
    post(API + '/read?source=' + encodeURIComponent(source));
  }
  function readAll() {
    items.forEach(function (n) { n.read = true; });
    paintCount(0);
    render();
    say('All marked as read');
    post(API + '/read');
  }
  // A delete takes the cards away at once (they slide out), then asks the server; the toast offers Undo with the ids the server cleared.
  function remove(ids, request, words) {
    var gone = {};
    ids.forEach(function (id) { gone[String(id)] = true; });
    var before = items;
    items = items.filter(function (n) { return !gone[String(n.id)]; });
    paintCount(items.filter(function (n) { return !n.read; }).length);
    render();
    request().then(function (answer) {
      if (!answer || !Array.isArray(answer.ids)) { items = before; render(); load(); say('That did not work. Try again.'); return; }
      if (answer.ids.length) { offerUndo(answer.ids, words(answer.ids.length)); }
    });
  }
  function deleteOne(id) {
    var n = findItem(id);
    if (!n) { return; }
    remove([n.id], function () { return post(API + '/' + n.id, 'DELETE'); }, function () { return 'Notification deleted'; });
  }
  function clearGroup(source) {
    var ids = groupItems(source).map(function (n) { return n.id; });
    if (!ids.length) { return; }
    delete expanded[source];
    remove(ids, function () { return post(API + '/clear?source=' + encodeURIComponent(source)); }, function (c) { return c === 1 ? 'Notification deleted' : c + ' notifications cleared'; });
  }
  function clearAll() {
    if (!items.length) { return; }
    expanded = {};
    remove(items.map(function (n) { return n.id; }), function () { return post(API + '/clear'); }, function (c) { return c === 1 ? '1 notification cleared' : 'All ' + c + ' notifications cleared'; });
  }

  // ------------------------------------------------------------------ the toast with Undo

  var toastLeft = 0, toastSince = 0;
  function offerUndo(ids, words) {
    if (!toastEl) { return; }
    endToast();
    undo = { ids: ids, timer: 0 };
    if (toastText) { toastText.textContent = words; }
    toastEl.hidden = false;
    toastLeft = 7000;
    runToast();
  }
  // the toast waits while the pointer is over it or the focus is in it, like the toasts of the toolkit
  function runToast() {
    if (!undo) { return; }
    clearTimeout(undo.timer);
    toastSince = Date.now();
    undo.timer = setTimeout(endToast, toastLeft);
  }
  function holdToast() {
    if (!undo) { return; }
    clearTimeout(undo.timer);
    toastLeft = Math.max(1500, toastLeft - (Date.now() - toastSince));
  }
  function endToast() {
    if (undo) { clearTimeout(undo.timer); }
    undo = null;
    if (toastEl) { toastEl.hidden = true; }
  }
  if (toastEl) {
    toastEl.addEventListener('pointerenter', holdToast);
    toastEl.addEventListener('pointerleave', runToast);
    toastEl.addEventListener('focusin', holdToast);
    toastEl.addEventListener('focusout', runToast);
    var undoBtn = $('[data-os-notify-undo]', toastEl);
    if (undoBtn) {
      undoBtn.addEventListener('click', function () {
        if (!undo) { return; }
        var ids = undo.ids;
        endToast();
        post(API + '/restore', 'POST', { ids: ids }).then(function (answer) {
          say(answer && answer.changed ? (answer.changed === 1 ? 'Notification restored' : answer.changed + ' notifications restored') : 'Too late to undo');
          load();
        });
        var first = $('.os-notify__main', listEl) || $('[data-os-notify-close]', panel);
        if (first) { first.focus({ preventScroll: true }); }
      });
    }
  }

  // ------------------------------------------------------------------ open and close

  function isOpen() { return !panel.hidden && !panel.classList.contains('is-leaving'); }
  function open(opts) {
    if (isOpen()) { return; }
    from = document.activeElement;
    if (window.MatOSOs && window.MatOSOs.closeOverlays) { window.MatOSOs.closeOverlays(); }
    panel.classList.remove('is-leaving');
    panel.hidden = false;
    $$('[data-os-notify]').forEach(function (b) { b.setAttribute('aria-expanded', 'true'); });
    if (sheet) { sheet.scrollTop = 0; }
    if (listEl) { listEl.scrollTop = 0; }
    render();
    load();
    try { if (!(history.state && history.state.osNotify)) { history.pushState({ os: 1, osNotify: 1 }, '', location.href); } } catch (e) { /* no history */ }
    var first = (opts && opts.focus) || $('[data-os-notify-close]', panel);
    if (first) { first.focus({ preventScroll: true }); }
  }
  // how: 'back' (Back closed it), 'open' (a window opens from it: its step in the history becomes the window's), else the person closed it.
  function close(how) {
    if (!isOpen()) { return; }
    try {
      if (history.state && history.state.osNotify && how !== 'back') {
        if (how === 'open') { history.replaceState({ os: 1 }, '', location.href); } else { popping = true; history.back(); }
      }
    } catch (e) { popping = false; }
    $$('[data-os-notify]').forEach(function (b) { b.setAttribute('aria-expanded', 'false'); });
    closeSwiped();
    var done = function () { panel.hidden = true; panel.classList.remove('is-leaving'); };
    if (reduced.matches) { done(); } else { panel.classList.add('is-leaving'); setTimeout(done, 180); }
    if (how !== 'open' && from && from.focus && document.contains(from)) { from.focus({ preventScroll: true }); }
    from = null;
  }
  function toggle() { if (isOpen()) { close(); } else { open(); } }

  // the bell and the tile of the panel MatOS
  document.addEventListener('click', function (e) {
    var b = e.target.closest ? e.target.closest('[data-os-notify]') : null;
    if (!b || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) { return; }
    e.preventDefault();
    toggle();
  });
  // a press beside the panel closes it (not the bell: its click toggles), and so does the focus going into a window
  document.addEventListener('pointerdown', function (e) {
    if (!isOpen() || phone.matches) { return; }
    var t = e.target;
    if (panel.contains(t) || (t.closest && t.closest('[data-os-notify], .os-menu'))) { return; }
    close();
  }, true);
  window.addEventListener('blur', function () {
    setTimeout(function () { if (isOpen() && document.activeElement && document.activeElement.tagName === 'IFRAME') { close('open'); } }, 0);
  });

  // ------------------------------------------------------------------ in the panel: clicks and keys

  var swallow = null; // the click that ends a swipe is no tap: { card, until }, only on that card
  panel.addEventListener('click', function (e) {
    var t = e.target;
    if (!t.closest) { return; }
    if (swallow && swallow.until > Date.now() && swallow.card.contains(t)) { swallow = null; e.preventDefault(); e.stopPropagation(); return; }
    swallow = null;
    if (t.closest('[data-os-notify-close]')) { close(); return; }
    var c = t.closest('[data-os-notify-id]');
    var groupEl = t.closest('[data-os-notify-group]');
    var source = groupEl ? groupEl.getAttribute('data-os-notify-group') : '';
    // a card that is slid open: a tap on it closes it, unless it is its Delete
    var openCard = t.closest('.os-notify__card.is-open');
    if (openCard && !t.closest('[data-os-notify-delete]')) { e.preventDefault(); settle(openCard, 0); return; }
    if (t.closest('[data-os-notify-toggle]')) {
      e.preventDefault();
      if (expanded[source]) { delete expanded[source]; } else { expanded[source] = true; }
      render();
      var head = $('[data-os-notify-group="' + cssEscape(source) + '"] .os-notify__main', listEl);
      if (head) { head.focus({ preventScroll: true }); }
      return;
    }
    if (t.closest('[data-os-notify-clear-group]')) { clearGroup(source); return; }
    if (t.closest('[data-os-notify-readall]')) { readAll(); return; }
    if (t.closest('[data-os-notify-clearall]')) { clearAll(); return; }
    var filter = t.closest('[data-os-notify-show]');
    if (filter) {
      show = filter.getAttribute('data-os-notify-show') === 'unread' ? 'unread' : 'all';
      $$('[data-os-notify-show]', panel).forEach(function (b) { b.setAttribute('aria-pressed', b === filter ? 'true' : 'false'); });
      render();
      return;
    }
    if (c && t.closest('[data-os-notify-read]')) {
      if (c.classList.contains('is-stack')) { readGroup(source); } else { toggleRead(c.getAttribute('data-os-notify-id')); }
      return;
    }
    if (c && t.closest('[data-os-notify-delete]')) {
      if (c.classList.contains('is-stack')) { clearGroup(source); } else { flyOut(c, function () { deleteOne(c.getAttribute('data-os-notify-id')); }); }
      return;
    }
    var openLink = t.closest('[data-os-notify-open]');
    if (c && openLink) {
      var n = findItem(c.getAttribute('data-os-notify-id'));
      if (n && !n.read) { n.read = true; paintCount(Math.max(0, unread - 1)); post(API + '/' + n.id + '/read'); }
      // a path of MatOS opens in a window (js/os.js hears the click of data-window after this), an address in a new tab: the panel goes either way
      if (openLink.hasAttribute('data-window')) { close('open'); } else if (openLink.tagName === 'A') { close(); } else { render(); }
      return;
    }
    // the links of the foot (data-window): the panel makes way for the window
    if (t.closest('[data-window]')) { close('open'); }
  });
  function cssEscape(s) { return window.CSS && CSS.escape ? CSS.escape(s) : String(s).replace(/["\\]/g, '\\$&'); }

  panel.addEventListener('keydown', function (e) {
    var t = e.target;
    if (e.key === 'Escape') {
      var openCard = $('.os-notify__card.is-open', panel);
      e.preventDefault();
      e.stopPropagation();
      if (openCard) { settle(openCard, 0); return; }
      close();
      return;
    }
    // the keys of a card: the arrows move, Delete deletes, R reads or unreads (never in a field)
    var c = t.closest && t.closest('[data-os-notify-id]');
    if (c && !e.ctrlKey && !e.metaKey && !e.altKey) {
      var source = c.getAttribute('data-os-notify-source');
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        var all = $$('.os-notify__main', listEl);
        var at = all.indexOf(c.querySelector('.os-notify__main'));
        var to = all[at + (e.key === 'ArrowDown' ? 1 : -1)];
        e.preventDefault();
        if (to) { to.focus(); }
        return;
      }
      if (e.key === 'Delete' || e.key === 'Backspace') {
        e.preventDefault();
        var cards = $$('.os-notify__card', listEl);
        var i = cards.indexOf(c);
        var next = cards[i + 1] || cards[i - 1];
        var nextId = next ? next.getAttribute('data-os-notify-id') : null;
        if (c.classList.contains('is-stack')) { clearGroup(source); } else { deleteOne(c.getAttribute('data-os-notify-id')); }
        var land = (nextId && $('[data-os-notify-id="' + nextId + '"] .os-notify__main', listEl)) || $('.os-notify__main', listEl) || $('[data-os-notify-close]', panel);
        if (land) { land.focus({ preventScroll: true }); }
        return;
      }
      if (e.key === 'r' || e.key === 'R') {
        e.preventDefault();
        if (c.classList.contains('is-stack')) { readGroup(source); } else { toggleRead(c.getAttribute('data-os-notify-id')); }
        return;
      }
    }
    // the arrow keys never turn the pages of the home screen from in here
    if (/^Arrow/.test(e.key)) { e.stopPropagation(); }
    if (e.key !== 'Tab' || !sheet) { return; }
    // the focus stays in the panel
    var f = $$('a[href], button:not([disabled])', sheet).filter(function (x) { return x.tabIndex !== -1 && !x.closest('[hidden]') && x.offsetParent !== null && getComputedStyle(x).visibility !== 'hidden'; });
    if (!f.length) { return; }
    if (e.shiftKey && document.activeElement === f[0]) { e.preventDefault(); f[f.length - 1].focus(); } else if (!e.shiftKey && document.activeElement === f[f.length - 1]) { e.preventDefault(); f[0].focus(); }
  });

  // ------------------------------------------------------------------ swipes: a card follows the finger (or the mouse) sideways

  var OPEN_AT = 92;      // how far a card stays open to show Delete
  var g = null;          // the swipe that runs
  function setX(c, x) { c.style.setProperty('--os-notify-x', x + 'px'); c.classList.toggle('is-left', x < 0); c.classList.toggle('is-right', x > 0); }
  function settle(c, x) {
    c.classList.remove('is-swiping', 'is-armed');
    c.classList.toggle('is-open', x !== 0);
    setX(c, x);
    if (x === 0) { setTimeout(function () { if (!c.classList.contains('is-swiping') && !c.classList.contains('is-open')) { c.classList.remove('is-left', 'is-right'); } }, 260); }
  }
  function closeSwiped(except) { $$('.os-notify__card.is-open', panel).forEach(function (c) { if (c !== except) { settle(c, 0); } }); }
  function flyOut(c, then) {
    if (reduced.matches) { then(); return; }
    c.classList.remove('is-swiping', 'is-open');
    c.classList.add('is-gone');
    setX(c, -c.offsetWidth - 24);
    setTimeout(then, 220);
  }
  panel.addEventListener('pointerdown', function (e) {
    if (g || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
    var face = e.target.closest && e.target.closest('.os-notify__face');
    if (!face || e.target.closest('.os-notify__acts')) { return; }
    var c = face.closest('.os-notify__card');
    g = { c: c, id: e.pointerId, x0: e.clientX, y0: e.clientY, x: 0, base: c.classList.contains('is-open') ? -OPEN_AT : 0, on: false, lastX: e.clientX, lastT: e.timeStamp, vx: 0 };
  });
  panel.addEventListener('pointermove', function (e) {
    if (!g || e.pointerId !== g.id) { return; }
    var dx = e.clientX - g.x0, dy = e.clientY - g.y0;
    if (!g.on) {
      if (Math.abs(dx) < 8 && Math.abs(dy) < 8) { return; }
      // mostly up or down: the list scrolls, no swipe
      if (Math.abs(dy) >= Math.abs(dx)) { g = null; return; }
      g.on = true;
      closeSwiped(g.c);
      g.c.classList.add('is-swiping');
      try { g.c.setPointerCapture(e.pointerId); } catch (err) { /* the pointer is gone */ }
    }
    e.preventDefault();
    var w = g.c.offsetWidth;
    var x = g.base + dx;
    // past the side with nothing to show it resists
    g.x = Math.max(-w, Math.min(w * 0.6, x));
    var dt = e.timeStamp - g.lastT;
    if (dt > 0) { g.vx = (e.clientX - g.lastX) / dt; }
    g.lastX = e.clientX;
    g.lastT = e.timeStamp;
    setX(g.c, g.x);
    g.c.classList.toggle('is-armed', g.x < -w * 0.5 || (g.x > 0 && g.x > Math.min(110, w * 0.3)));
  }, { passive: false });
  function endSwipe(e, cancelled) {
    if (!g || e.pointerId !== g.id) { return; }
    var s = g;
    g = null;
    if (!s.on) { return; }
    swallow = { card: s.c, until: Date.now() + 400 };
    var c = s.c, w = c.offsetWidth, x = cancelled ? 0 : s.x;
    var source = c.getAttribute('data-os-notify-source');
    var stack = c.classList.contains('is-stack');
    if (x < -w * 0.5 || (x < -OPEN_AT && s.vx < -1.2)) {
      // a long swipe to the left: deleted at once (a stack: its group)
      flyOut(c, function () { if (stack) { clearGroup(source); } else { deleteOne(c.getAttribute('data-os-notify-id')); } });
    } else if (x < -OPEN_AT * 0.55 || (x < -12 && s.vx < -0.4)) {
      settle(c, -OPEN_AT);
    } else if (x > Math.min(110, w * 0.3) || (x > 24 && s.vx > 0.6)) {
      settle(c, 0);
      if (stack) { readGroup(source); } else { toggleRead(c.getAttribute('data-os-notify-id')); }
    } else {
      settle(c, 0);
    }
  }
  panel.addEventListener('pointerup', function (e) { endSwipe(e, false); });
  panel.addEventListener('pointercancel', function (e) { endSwipe(e, true); });
  panel.addEventListener('dragstart', function (e) { if (e.target.closest && e.target.closest('.os-notify__card')) { e.preventDefault(); } });

  // ------------------------------------------------------------------ a phone: pulled down from the top edge, pushed up on its grip

  var pull = null;
  document.addEventListener('touchstart', function (e) {
    if (!phone.matches || isOpen() || e.touches.length !== 1) { return; }
    var t = e.touches[0];
    var target = e.target;
    var top = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--os-notify-pull')) || 28;
    if (t.clientY > top || (target.closest && target.closest('.os-window, .os-drawer, .os-center, .os-menu, .os-folder, .os-gallery, dialog, input'))) { return; }
    pull = { x0: t.clientX, y0: t.clientY };
  }, { passive: true });
  document.addEventListener('touchmove', function (e) {
    if (!pull || e.touches.length !== 1) { return; }
    var t = e.touches[0];
    var dy = t.clientY - pull.y0, dx = Math.abs(t.clientX - pull.x0);
    if (dx > 40 && dx > dy) { pull = null; return; }
    if (dy > 60) { pull = null; open(); }
  }, { passive: true });
  document.addEventListener('touchend', function () { pull = null; }, { passive: true });

  var grip = $('[data-os-notify-grip]', panel);
  if (grip) {
    var up = null;
    grip.addEventListener('pointerdown', function (e) { up = { id: e.pointerId, y0: e.clientY }; try { grip.setPointerCapture(e.pointerId); } catch (err) { /* gone */ } });
    grip.addEventListener('pointermove', function (e) {
      if (!up || e.pointerId !== up.id || !sheet) { return; }
      var dy = Math.min(0, e.clientY - up.y0);
      if (!reduced.matches) { sheet.style.setProperty('--os-notify-drag', dy + 'px'); }
    });
    var done = function (e) {
      if (!up || e.pointerId !== up.id) { return; }
      var dy = e.clientY - up.y0;
      up = null;
      if (sheet) { sheet.style.removeProperty('--os-notify-drag'); }
      if (dy < -50 || dy === 0) { close(); }
    };
    grip.addEventListener('pointerup', done);
    grip.addEventListener('pointercancel', function () { up = null; if (sheet) { sheet.style.removeProperty('--os-notify-drag'); } });
  }

  // ------------------------------------------------------------------ for js/os.js

  // Back with the panel open closes it; the step it took away itself is no step of the windows (os.js asks this first on popstate).
  function back() {
    if (popping) { popping = false; return true; }
    if (isOpen()) { close('back'); return true; }
    return false;
  }
  window.MatOSNotify = { bell: bell, open: open, close: close, isOpen: isOpen, back: back };

  // the icon of MatOS has no number of its own when the page is drawn: it asks at once
  bell();
})();
