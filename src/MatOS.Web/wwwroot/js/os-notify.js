/* MatOS: the notification center of the home screen (Pages/Shared/_Launcher.cshtml #os-notify, css/os-notify.css; docs/ARCHITECTURE.md "Notifications").
   Plain JavaScript, no build step. It loads after js/os.js and keeps to the notifications, so the rest of the home screen stays in os.js.

   THE BELL. The bell of the status bar (data-os-notify) opens a panel that slides in from the right below the status bar, beside the windows (a click
   beside it or Tab out of it closes it); on a phone (no status bar) it is a modal sheet that fills the screen, opened by the tile of the panel MatOS or by
   pulling down from the top edge (below the inset of a notch), closed by its X, Escape, Back and a swipe up on its grip. The number on the bell (and on the
   app MatOS) is GET /api/notifications: every 30 seconds while the tab is seen, when it is seen again, after a page loaded in a window (os.js calls
   MatOSNotify.bell()) and after every change made here. The home screen never reloads for it.

   THE LIST. Grouped by the app that raised them (MatOS, an app), newest first, with the app's icon and a time in words. A group of more than one is a stack
   that a tap opens (Show less closes it again). A card:
   - a tap opens its link (a window for a path of MatOS, a new tab for an address) and marks it read;
   - a swipe to the right marks it read (or unread again); a swipe to the left shows Delete, a long swipe deletes at once (on a stack: the whole group);
   - without gestures: the buttons on the card (shown on hover and focus), and the keys: Delete or Backspace deletes, R reads or unreads, the arrows move
     from card to card, Escape closes the panel. The keys pressed in the panel stay there (no shortcut of the home screen behind it).
   Clear all, Clear (a group) and Mark all as read are on top. Every delete shows a toast with Undo, said aloud with its key (U or Ctrl+Z): nothing asks
   first. Undo posts the token the clear answered to /api/notifications/restore. All and Unread filter the list. A finger that moves less than a few pixels
   is a tap; a move that is mostly vertical scrolls. prefers-reduced-motion drops the slides (the CSS) and the fly-out.
   The changes go to the server one after the other; a list asked for before the last change is dropped, a list that changes nothing redraws nothing (only
   the times), and a new one waits while a card is swiped or open. When a card or a button with the focus goes, the focus goes to the next card. */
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
  var undo = null;       // { token, timer }: the last clear, while its toast shows
  var changes = 0;       // counts the changes made here: a list asked for before the last one is out of date when it comes
  var landing = null;    // the card the focus goes to when the one that had it is gone (set by each action on a card)
  var stale = false;     // a newer list came while a card was swiped or open: it is drawn when the card is let go
  var drawn = '';        // what the list showed last time (the redraw is skipped when nothing changed)

  // A reload while the panel was open: its step in the history is the home screen's now (as the drawer does).
  try { if (history.state && history.state.osNotify) { history.replaceState({ os: 1 }, '', location.href); } } catch (e) { /* no history */ }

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
  // One look: the number, and the list when the panel is open (it is only fetched for the panel). It waits for the changes sent before it, and an answer
  // to a look asked for before a later change here is dropped: it would bring back a card just deleted or read.
  function load() {
    var open = isOpen();
    var asked;
    return queue.then(function () {
      asked = changes;
      return fetch(API + '?limit=' + (open ? 100 : 1), { credentials: 'same-origin', headers: { 'Accept': 'application/json' } });
    }).then(function (r) { return r.ok && !r.redirected ? r.json() : null; })
      .then(function (answer) {
        if (!answer || typeof answer.unread !== 'number' || asked !== changes) { return; }
        paintCount(answer.unread);
        if (open && isOpen() && Array.isArray(answer.items)) {
          items = answer.items;
          loaded = true;
          // never under a finger or a card slid open: drawn when it is let go
          if (busy()) { stale = true; } else { render(); }
        }
      }).catch(function () { /* the next look */ });
  }
  function busy() { return !!(g && g.on) || !!$('.os-notify__card.is-open, .os-notify__card.is-gone', listEl); }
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

  // What had the focus, in words that survive a redraw: its card or group and which of their controls.
  var PARTS = ['data-os-notify-read', 'data-os-notify-delete', 'data-os-notify-toggle', 'data-os-notify-clear-group'];
  function focusNow() {
    var a = document.activeElement;
    if (!a || !panel.contains(a)) { return null; }
    var cardEl = a.closest('[data-os-notify-id]'), groupEl = a.closest('[data-os-notify-group]');
    var part = PARTS.filter(function (p) { return a.hasAttribute(p); })[0] || (a.classList.contains('os-notify__main') ? 'main' : null);
    return { el: a, id: cardEl ? cardEl.getAttribute('data-os-notify-id') : null, group: groupEl ? groupEl.getAttribute('data-os-notify-group') : null, part: part };
  }
  function focusAgain(was) {
    if (!was || (document.contains(was.el) && !was.el.disabled && panel.contains(document.activeElement))) { return; }
    var to = null;
    if (was.id) {
      var cardEl = $('[data-os-notify-id="' + cssEscape(was.id) + '"]', listEl);
      if (cardEl) { to = (was.part && was.part !== 'main' && $('.os-notify__face [' + was.part + ']', cardEl)) || $('.os-notify__main', cardEl); }
    } else if (was.group && was.part) {
      to = $('[data-os-notify-group="' + cssEscape(was.group) + '"] .os-notify__ghead [' + was.part + ']', listEl);
    }
    if (!to && landing) { to = $('[data-os-notify-id="' + cssEscape(landing) + '"] .os-notify__main', listEl); }
    if (!to && was.group) { to = $('[data-os-notify-group="' + cssEscape(was.group) + '"] .os-notify__main', listEl); }
    to = to || $('.os-notify__main', listEl) || (undo && $('[data-os-notify-undo]', panel)) || $('[data-os-notify-close]', panel);
    if (to) { to.focus({ preventScroll: true }); }
  }
  // the card after this one (or before it, at the end): where the focus goes when it leaves
  function neighbour(el) {
    var cards = $$('.os-notify__card', listEl);
    var first = el.classList.contains('os-notify__card') ? el : $('.os-notify__card', el);
    var last = el.classList.contains('os-notify__card') ? el : $$('.os-notify__card', el).pop();
    var next = cards[cards.indexOf(last) + 1] || cards[cards.indexOf(first) - 1];
    return next ? next.getAttribute('data-os-notify-id') : null;
  }

  function render() {
    if (!listEl) { return; }
    var was = focusNow();
    stale = false;
    var all = groups();
    // nothing new to show (a look every 30 seconds): only the times are written again, so the focus and the reading place stay
    var sig = JSON.stringify([loaded, show, expanded, all.map(function (g) { return [g.key, g.items.map(function (n) { return [n.id, n.read, n.title, n.text, n.count, n.resolved, n.at]; })]; })]);
    if (sig === drawn && loaded) {
      $$('.os-notify__time', listEl).forEach(function (t) { t.textContent = when(t.getAttribute('datetime')); });
      return;
    }
    drawn = sig;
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
    focusAgain(was);
    landing = null;
  }

  function say(text) { if (liveEl) { liveEl.textContent = ''; setTimeout(function () { liveEl.textContent = text; }, 30); } }

  // ------------------------------------------------------------------ what can be done

  function findItem(id) { return items.filter(function (n) { return String(n.id) === String(id); })[0] || null; }
  function groupItems(source) { return items.filter(function (n) { return (n.app || n.source || '') === source; }); }
  function cardOf(id) { return $('[data-os-notify-id="' + cssEscape(String(id)) + '"]', listEl); }
  function groupOf(source) { return $('[data-os-notify-group="' + cssEscape(source) + '"]', listEl); }
  // before an action on a card or a group: where the focus goes if it leaves the list (a delete, Read under Unread)
  function landFrom(el) { landing = el ? neighbour(el) : null; }

  function toggleRead(id) {
    var n = findItem(id);
    if (!n) { return; }
    changes++;
    landFrom(cardOf(id));
    n.read = !n.read;
    paintCount(Math.max(0, unread + (n.read ? -1 : 1)));
    render();
    say(n.read ? 'Marked as read' : 'Marked as unread');
    post(API + '/' + n.id + '/' + (n.read ? 'read' : 'unread'));
  }
  function readGroup(source) {
    var changed = groupItems(source).filter(function (n) { return !n.read; });
    changes++;
    landFrom(groupOf(source));
    changed.forEach(function (n) { n.read = true; });
    paintCount(Math.max(0, unread - changed.length));
    render();
    say(changed.length ? changed.length + ' marked as read' : 'Everything was read already');
    post(API + '/read?source=' + encodeURIComponent(source));
  }
  function readAll() {
    changes++;
    items.forEach(function (n) { n.read = true; });
    paintCount(0);
    render();
    say('All marked as read');
    post(API + '/read');
  }
  // A delete takes the cards away at once (they slide out), then asks the server; the toast offers Undo with the token of the clear. The bell counts the
  // unread ones taken away off its own number (the list holds the newest 100 only).
  function remove(ids, request, words, from) {
    var gone = {};
    ids.forEach(function (id) { gone[String(id)] = true; });
    var before = items, count = unread;
    var taken = items.filter(function (n) { return gone[String(n.id)] && !n.read; }).length;
    changes++;
    landFrom(from);
    items = items.filter(function (n) { return !gone[String(n.id)]; });
    paintCount(Math.max(0, unread - taken));
    render();
    request().then(function (answer) {
      if (!answer || typeof answer.changed !== 'number') { items = before; paintCount(count); render(); load(); say('That did not work. Try again.'); return; }
      if (answer.changed > 0 && answer.undo) { offerUndo(answer.undo, words(answer.changed)); }
    });
  }
  function deleteOne(id) {
    var n = findItem(id);
    if (!n) { return; }
    remove([n.id], function () { return post(API + '/' + n.id, 'DELETE'); }, function () { return 'Notification deleted'; }, cardOf(id));
  }
  function clearGroup(source) {
    var ids = groupItems(source).map(function (n) { return n.id; });
    if (!ids.length) { return; }
    var el = groupOf(source);
    delete expanded[source];
    remove(ids, function () { return post(API + '/clear?source=' + encodeURIComponent(source)); }, function (c) { return c === 1 ? 'Notification deleted' : c + ' notifications cleared'; }, el);
  }
  function clearAll() {
    if (!items.length) { return; }
    expanded = {};
    remove(items.map(function (n) { return n.id; }), function () { return post(API + '/clear'); }, function (c) { return c === 1 ? '1 notification cleared' : 'All ' + c + ' notifications cleared'; }, null);
  }

  // ------------------------------------------------------------------ the toast with Undo

  // It is said through the live region that is always there (a region that appears with its words is often not read), with the key that undoes it: U or
  // Ctrl+Z anywhere in the panel. With nothing left in the list to stand on, the focus goes to Undo.
  var toastLeft = 0, toastSince = 0;
  function offerUndo(token, words) {
    if (!toastEl) { return; }
    endToast();
    undo = { token: token, timer: 0 };
    if (toastText) { toastText.textContent = words; }
    toastEl.hidden = false;
    toastLeft = 10000;
    runToast();
    say(words + '. Press U to undo.');
    var a = document.activeElement;
    if (isOpen() && (!a || !panel.contains(a) || a.disabled || a.hasAttribute('data-os-notify-close'))) {
      var b = $('[data-os-notify-undo]', toastEl);
      if (b) { b.focus({ preventScroll: true }); }
    }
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
    var had = toastEl && toastEl.contains(document.activeElement);
    undo = null;
    if (toastEl) { toastEl.hidden = true; }
    if (had) { var to = $('.os-notify__main', listEl) || $('[data-os-notify-close]', panel); if (to) { to.focus({ preventScroll: true }); } }
  }
  function undoLast() {
    if (!undo) { return; }
    var token = undo.token;
    endToast();
    changes++;
    post(API + '/restore', 'POST', { undo: token }).then(function (answer) {
      say(answer && answer.changed ? (answer.changed === 1 ? 'Notification restored' : answer.changed + ' notifications restored') : 'Too late to undo');
      load();
    });
  }
  if (toastEl) {
    toastEl.addEventListener('pointerenter', holdToast);
    toastEl.addEventListener('pointerleave', runToast);
    toastEl.addEventListener('focusin', holdToast);
    toastEl.addEventListener('focusout', runToast);
    var undoBtn = $('[data-os-notify-undo]', toastEl);
    if (undoBtn) {
      undoBtn.addEventListener('click', undoLast);
    }
  }

  // ------------------------------------------------------------------ open and close

  function isOpen() { return !panel.hidden && !panel.classList.contains('is-leaving'); }
  function open(opts) {
    if (isOpen()) { return; }
    // opened from the panel MatOS (its tile, on a phone): that panel goes, so the focus comes back to the planet in the dock that opened it
    var before = document.activeElement;
    var fromCenter = !!(before && before.closest && before.closest('#os-center'));
    var handed = window.MatOSOs && window.MatOSOs.closeOverlays ? window.MatOSOs.closeOverlays() : false;
    from = fromCenter ? $$('[data-os-center]').filter(function (b) { return b.offsetParent !== null; })[0] || null : before;
    panel.classList.remove('is-leaving');
    // a sheet over the whole screen on a phone (modal, the focus kept in it); beside the windows on a larger screen (Tab may leave it, and it closes)
    panel.setAttribute('aria-modal', phone.matches ? 'true' : 'false');
    panel.hidden = false;
    $$('[data-os-notify]').forEach(function (b) { b.setAttribute('aria-expanded', 'true'); });
    if (sheet) { sheet.scrollTop = 0; }
    if (listEl) { listEl.scrollTop = 0; }
    render();
    load();
    // its own step in the history; a step the drawer or the panel MatOS handed over is taken over, so no Back is spent on nothing
    try {
      if (handed) { history.replaceState({ os: 1, osNotify: 1 }, '', location.href); } else if (!(history.state && history.state.osNotify)) { history.pushState({ os: 1, osNotify: 1 }, '', location.href); }
    } catch (e) { /* no history */ }
    var first = (opts && opts.focus) || $('[data-os-notify-close]', panel);
    if (first) { first.focus({ preventScroll: true }); }
  }
  // how: 'back' (Back closed it), 'open' (a window opens from it: its step in the history becomes the window's), 'leave' (the person went elsewhere: the
  // step goes back, the focus stays where they went), else the person closed it (the focus goes back to the bell).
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
    if (how !== 'open' && how !== 'leave' && from && from.focus && document.contains(from)) { from.focus({ preventScroll: true }); }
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
    close('leave');
  }, true);
  window.addEventListener('blur', function () {
    // no window opens from here: the panel gives its step in the history back
    setTimeout(function () { if (isOpen() && document.activeElement && document.activeElement.tagName === 'IFRAME') { close('leave'); } }, 0);
  });
  // on a larger screen the panel sits beside the windows: Tab out of it closes it, as a click beside it does
  panel.addEventListener('focusout', function (e) {
    var to = e.relatedTarget;
    if (!isOpen() || phone.matches || !to || panel.contains(to) || (to.closest && to.closest('[data-os-notify]'))) { return; }
    close('leave');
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
      if (n && !n.read) { changes++; n.read = true; paintCount(Math.max(0, unread - 1)); post(API + '/' + n.id + '/read'); }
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
    // the keys pressed in here are the panel's: no shortcut of the home screen behind it (the arrows turn its pages, / goes to its search)
    e.stopPropagation();
    // U or Ctrl+Z: the undo of the last clear, while its toast shows
    if (undo && !e.altKey && ((e.key === 'u' || e.key === 'U') && !e.ctrlKey && !e.metaKey || (e.key === 'z' || e.key === 'Z') && (e.ctrlKey || e.metaKey) && !e.shiftKey)) {
      e.preventDefault();
      undoLast();
      return;
    }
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
        // the focus goes on to the next card (remove() and render() see to it)
        if (c.classList.contains('is-stack')) { clearGroup(source); } else { deleteOne(c.getAttribute('data-os-notify-id')); }
        return;
      }
      if (e.key === 'r' || e.key === 'R') {
        e.preventDefault();
        if (c.classList.contains('is-stack')) { readGroup(source); } else { toggleRead(c.getAttribute('data-os-notify-id')); }
        return;
      }
    }
    if (e.key !== 'Tab' || !sheet || !phone.matches) { return; }
    // on a phone the sheet is modal: the focus stays in it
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
    if (x === 0) {
      setTimeout(function () {
        if (!c.classList.contains('is-swiping') && !c.classList.contains('is-open')) { c.classList.remove('is-left', 'is-right'); }
        // a newer list that came meanwhile
        if (stale && !busy()) { render(); }
      }, 260);
    }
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

  var PULL = 28;         // how far below the inset at the top a pull may begin
  var pull = null;
  document.addEventListener('touchstart', function (e) {
    if (!phone.matches || isOpen() || e.touches.length !== 1) { return; }
    var t = e.touches[0];
    var target = e.target;
    // the top edge below what the device keeps for itself (a notch: the sheet's padding is that inset), where the system's own pull does not begin
    var top = (sheet ? parseFloat(getComputedStyle(sheet).paddingTop) || 0 : 0) + PULL;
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
