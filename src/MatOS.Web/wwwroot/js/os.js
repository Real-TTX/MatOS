/* MatOS: the behaviour of the home screen (Pages/Shared/_Launcher.cshtml, css/os.css). Plain JavaScript, no build step.

   WINDOWS, like a desktop. Anything with data-window opens that page in a window of its own (an iframe; a page of MatOS drops its menu there,
   js/window-mode.js). Several windows are open side by side:
   - the bar moves a window, its edges and corners size it, a click anywhere in it brings it to the front;
   - red closes it, yellow puts it away (the app stays as it is), green fills the screen; a double click on the bar fills the screen too;
   - dragged to the top of the screen it fills it, dragged to the left or right edge it takes that half; dragged away it has its own size again;
   - the dock is the taskbar: a dot under an app that has a window, an icon for every window that has none there; a click brings the window to the
     front, a click on the one in front puts it away. The logo in the status bar opens the menu of MatOS (about it, the settings, the updates, Show the desktop, sign out);
   - every app remembers where its window was and how large (this browser), and a reload of the home screen brings the windows back (this tab).
   The address keeps the page of the window in front (#/Store). On a phone a window fills the screen and the bar at its bottom goes home.

   An installed app opens in a window too; its menu (a right click, a long press) opens it in a new tab instead, and can make that the default for
   this app (kept in this browser).

   The person arranges the home screen, and the account keeps it (PUT /api/home: pages, what is off the screen, the sizes of the widgets, the dock, the folders):
   - a right click (a long press on a touch screen) gives everything its menu: an app, a widget, the dock, a window's bar, the empty screen;
     Shift with the right click is the browser's own menu, and a field keeps the browser's menu (to paste);
   - a thing is dragged with the mouse to another place; at the edge of the screen, or over a dot, the page turns (past the last one a new page begins);
   - "Edit the home screen" makes the things wiggle: a finger drags them too, a minus takes one off the screen, "Show again" brings it back;
   - the pages turn with a swipe, the dots below them, or the arrow keys;
   - the dock keeps the apps the person drags there (or "Keep in Dock"), in their order; dragged away above it, an icon leaves it;
   - an app dropped on the middle of another makes a folder of the two (named at once, renamed by a click on its name), dropped on a folder it goes in,
     and dragged out of the open folder it is on the page again;
   - "Add a widget" opens the widget gallery: every widget with a live preview and its sizes, added by a click or a drag; a removed widget waits there, and
     while editing a widget has a size handle.
   The drawer All apps (the button in the dock, a swipe up, the search above the dock, the menus) has every app the person may use in one grid, A to Z, wherever it
   is: on a page, in a folder, in the dock, nowhere. Dragged out of it an app goes onto the page or into the dock; its menu adds it to the home screen or keeps it
   in the dock. Escape, a swipe down, a click beside the apps and Back close it.
   The home screen refreshes itself without a reload (refresh(): the things are fetched and put in place), so the windows stay.
   The search above the dock opens the drawer with what is typed (the key / puts the focus there). The clocks tick here. */
(function () {
  'use strict';

  var layer = document.getElementById('os-windows');
  var template = document.getElementById('os-window-template');
  if (!layer || !template) { return; }
  // The home screen inside one of its own windows (a page that led back to it) is not a second desktop (js/window-mode.js closes that window).
  try { if (window.top !== window.self && window.top.location.origin === location.origin) { return; } } catch (e) { /* framed by someone else */ }

  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var html = document.documentElement;
  var body = document.body;
  var dock = $('.os-dock');
  var dockKept = $('[data-os-dock]');
  var dockSpare = $('[data-os-dockable]');
  var statusBar = $('.os-status');
  var activeName = $('[data-os-active]');
  var snapEl = $('[data-os-snap]');
  var instance = html.getAttribute('data-os') || 'MatOS';
  var reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  var phone = window.matchMedia('(max-width: 700px)');
  var PREFS = 'matos.os.window.';
  var GEO = 'matos.os.geo.';
  var OPEN = 'matos.os.windows';
  var PAGE = 'matos.os.page';
  var LEGACY = 'mattiverse.os.';

  // An icon an app serves itself (its launcher, <img data-fallback>) comes from the app's address, which this browser may not reach (yet): before the
  // certificate is there, or from a device at home without the internet. Then the icon of the catalog takes its place, once. An image that failed
  // before this ran is caught too; the error of an image does not bubble, so it is heard on the way down.
  function iconFallback(img) {
    var other = img.getAttribute('data-fallback');
    img.removeAttribute('data-fallback');
    if (other && img.getAttribute('src') !== other) { img.src = other; }
  }
  document.addEventListener('error', function (e) {
    if (e.target && e.target.tagName === 'IMG' && e.target.hasAttribute('data-fallback')) { iconFallback(e.target); }
  }, true);
  $$('img[data-fallback]').forEach(function (img) { if (img.complete && img.naturalWidth === 0) { iconFallback(img); } });

  // MatOS was called Mattiverse until 2026-11 and kept the places of the windows (localStorage) and the open windows of a tab (sessionStorage) under
  // mattiverse.os.*: they move to matos.os.* once (a key that is there already wins), so the windows come back where they were. The browser keeps them per
  // address: this helps where the address stays (host:port); at matos.<domain> nothing of mattiverse.<domain> can be read (docs/ARCHITECTURE.md).
  function moveLegacyKeys(storage) {
    try {
      var store = storage();
      var old = [];
      for (var i = 0; i < store.length; i++) {
        var key = store.key(i);
        if (key && key.indexOf(LEGACY) === 0) { old.push(key); }
      }
      old.forEach(function (key) {
        var now = 'matos.os.' + key.slice(LEGACY.length);
        if (store.getItem(now) === null) { store.setItem(now, store.getItem(key)); }
        store.removeItem(key);
      });
    } catch (e) { /* private mode, or no storage */ }
  }
  moveLegacyKeys(function () { return window.localStorage; });
  moveLegacyKeys(function () { return window.sessionStorage; });
  var MINW = 380;
  var MINH = 260;

  // ------------------------------------------------------------------ the windows

  var wins = [];
  var zTop = 10;
  var seq = 0;
  var mv = null;
  var restoring = false;

  function centre(el) {
    var r = el.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }
  function byEl(el) { return wins.filter(function (w) { return w.el === el; })[0] || null; }
  function byId(id) { return wins.filter(function (w) { return String(w.id) === String(id); })[0] || null; }
  function windowOf(app) { return wins.filter(function (w) { return w.app === app && !w.leaving; })[0] || null; }
  // The window in front: the topmost one that is on the screen.
  function active() {
    var top = null;
    wins.forEach(function (w) { if (!w.min && !w.leaving && (!top || w.z > top.z)) { top = w; } });
    return top;
  }
  // The apps the person keeps in the dock (an icon for a window comes after them).
  function pinned(app) {
    return dockKept ? $$('.os-dock__app[data-window]', dockKept).filter(function (a) { return a.getAttribute('data-window') === app; })[0] || null : null;
  }
  function sourceOf(app) {
    return pinned(app) || $$('.os-app[data-window]').filter(function (a) { return a.getAttribute('data-window') === app; })[0] || null;
  }
  // The name a window keeps whatever page it shows: the one of a launcher an app put on the home screen (data-window-name; contract 2, contributes.launchers).
  // The window is the launcher's (its own data-window), so "Terminal" stays "Terminal" and does not take the name of the page that shows the app (Apps/Open).
  function windowName(app) {
    var el = $$('[data-window-name][data-window]').filter(function (a) { return a.getAttribute('data-window') === app; })[0];
    return el ? el.getAttribute('data-window-name') : null;
  }
  // A page with no icon of its own on the home screen: the details of an app take the app's icon, a page further in its section's (/Settings/System the one of /Settings).
  function kinOf(url) {
    if (!url) { return null; }
    var app = $$('.os-app[data-details]').filter(function (a) { return a.getAttribute('data-details') === url; })[0];
    if (app) { return app; }
    var section = /^\/[^/?#]+/.exec(url);
    return section && section[0] !== url ? sourceOf(section[0]) : null;
  }

  // The looks Retro and Modern (data-os-look on <html>, Core/Users/Looks; css/os-retro.css, css/os-modern.css): the status bar and the dock are one taskbar at the bottom edge, always, not only
  // while a window fills the screen, and a window begins at the top of the screen. A phone has the shape of every look: no status bar, the dock.
  // What a look changes in the shape: below (the taskbar is at the bottom), buttons (every window has a button with its name, the apps stand under Programs in the
  // menu of the Start button: Retro), start (the button of All apps is the Start button, the drawer its menu: Modern, css/os-modern.css).
  var SHAPES = { matos: {}, retro: { below: true, buttons: true }, modern: { below: true, start: true } };
  function lookNow() { return html.getAttribute('data-os-look') || 'matos'; }
  function shape() { return (!phone.matches && SHAPES[lookNow()]) || SHAPES.matos; }
  function barBelow() { return !!shape().below; }

  // Where windows may be: below the status bar, and (filling the screen, or a half) above the dock; with the taskbar, right down to it.
  function area() {
    if (barBelow() && dock) {
      // (the top: what the device keeps for itself, the padding of the desktop there)
      var desk = $('.os-desktop');
      return { top: desk ? parseFloat(getComputedStyle(desk).paddingTop) || 0 : 0, right: window.innerWidth, bottom: Math.round(dock.getBoundingClientRect().top) };
    }
    var top = statusBar ? statusBar.getBoundingClientRect().bottom : 0;
    var bottom = window.innerHeight;
    if (body.classList.contains('os-taskbar')) {
      bottom = window.innerHeight - taskbarHeight();
    } else if (dock && !phone.matches) {
      var d = dock.getBoundingClientRect();
      if (d.height && d.top > top + MINH) { bottom = d.top - 10; }
    }
    return { top: top, right: window.innerWidth, bottom: bottom };
  }
  function modeRect(mode) {
    var a = area();
    var h = a.bottom - a.top;
    var half = Math.round(a.right / 2);
    if (mode === 'max') { return { x: 0, y: a.top, w: a.right, h: h }; }
    // (a taskbar that is always there: edge to edge, no air between the windows)
    if (barBelow() && (mode === 'left' || mode === 'right')) { return { x: mode === 'left' ? 0 : half, y: a.top, w: mode === 'left' ? half : a.right - half, h: h }; }
    if (mode === 'left') { return { x: 8, y: a.top + 8, w: half - 12, h: h - 8 }; }
    if (mode === 'right') { return { x: half + 4, y: a.top + 8, w: a.right - half - 12, h: h - 8 }; }
    return null;
  }
  function defaultRect() {
    var a = area();
    var w = Math.min(1180, a.right - 64);
    var h = Math.min(800, a.bottom - a.top - 28);
    return { x: Math.round((a.right - w) / 2), y: Math.round(a.top + Math.max(12, (a.bottom - a.top - h) / 2)), w: w, h: h };
  }
  // A window keeps its bar on the screen, whatever the size of the browser.
  function clampRect(r) {
    var a = area();
    r.w = Math.round(Math.max(MINW, Math.min(r.w, a.right)));
    r.h = Math.round(Math.max(MINH, Math.min(r.h, window.innerHeight - a.top)));
    r.x = Math.round(Math.max(140 - r.w, Math.min(r.x, a.right - 140)));
    r.y = Math.round(Math.max(a.top, Math.min(r.y, lowest(a))));
    return r;
  }
  // How far down the bar of a window may go: a taskbar that is always there never covers it.
  function lowest(a) { return barBelow() ? a.bottom - 30 : window.innerHeight - 48; }
  function validRect(r) {
    return r && [r.x, r.y, r.w, r.h].every(function (n) { return typeof n === 'number' && isFinite(n); }) ? { x: r.x, y: r.y, w: r.w, h: r.h } : null;
  }
  function validMode(m) { return m === 'max' || m === 'left' || m === 'right' ? m : 'normal'; }
  function remembered(app) {
    try {
      var g = JSON.parse(localStorage.getItem(GEO + app) || 'null');
      var r = validRect(g);
      return r ? { rect: r, mode: validMode(g.mode) } : null;
    } catch (e) { return null; }
  }
  function remember(w) {
    try { localStorage.setItem(GEO + w.app, JSON.stringify({ x: w.rect.x, y: w.rect.y, w: w.rect.w, h: w.rect.h, mode: w.mode })); } catch (e) { /* private mode */ }
  }

  // Puts the window where its state says (its own place, the whole screen, a half). On a phone the stylesheet fills the screen with it.
  function place(w, glide) {
    var r = modeRect(w.mode) || w.rect;
    var el = w.el;
    if (glide && !reduced && !w.min) {
      el.classList.add('is-settling');
      clearTimeout(w.settling);
      w.settling = setTimeout(function () { el.classList.remove('is-settling'); }, 280);
    }
    el.style.left = r.x + 'px';
    el.style.top = r.y + 'px';
    el.style.width = r.w + 'px';
    el.style.height = r.h + 'px';
    el.classList.toggle('is-max', w.mode === 'max');
    el.classList.toggle('is-tiled', w.mode === 'left' || w.mode === 'right');
    var max = $('[data-win-max]', el);
    if (max) { max.setAttribute('aria-pressed', w.mode === 'max' ? 'true' : 'false'); }
  }

  // A window grows out of its icon and shrinks back into it; without one it fades.
  function animateWin(w, name, from, done) {
    if (w.anim) { w.anim(); }
    if (reduced) { if (done) { done(); } return; }
    var el = w.el;
    if (from) {
      var r = el.getBoundingClientRect();
      el.style.transformOrigin = (from.x - r.left) + 'px ' + (from.y - r.top) + 'px';
    }
    el.classList.add(name);
    var timer = null;
    var onEnd = function (e) { if (e.target === el) { end(); } };
    function end() {
      clearTimeout(timer);
      el.removeEventListener('animationend', onEnd);
      w.anim = null;
      el.classList.remove(name);
      el.style.transformOrigin = '';
      if (done) { done(); }
    }
    el.addEventListener('animationend', onEnd);
    timer = setTimeout(end, 700);
    w.anim = end;
  }
  function originOf(w) {
    var el = w.entry || pinned(w.app) || w.source;
    return el && body.contains(el) && el.getClientRects().length ? centre(el) : null;
  }

  function setIcon(w, source) {
    var picOf = function (el) { return el ? el.querySelector('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico, :scope > .os-ico, :scope > .mv-appicon') : null; };
    // A window opened from a widget, a page or the address has no icon of its own: the one of the same page in the dock or on the home screen.
    var pic = picOf(source) || picOf(sourceOf(w.app)) || (w.url !== w.app ? picOf(sourceOf(w.url)) : null) || picOf(kinOf(w.url));
    var make = function () {
      if (pic) { return pic.cloneNode(true); }
      var blank = document.createElement('span');
      blank.className = 'os-ico os-ico--window';
      blank.innerHTML = icon('monitor');
      return blank;
    };
    w.iconEl.innerHTML = '';
    w.iconEl.appendChild(make());
    if (w.entry) { w.entry.innerHTML = ''; w.entry.appendChild(make()); }
  }
  function setTitle(w, text) {
    w.title = text || '';
    w.titleEl.textContent = w.title;
    w.el.setAttribute('aria-label', w.title || 'Window');
    w.frame.setAttribute('title', w.title || 'Window');
    if (w.entry) {
      w.entry.setAttribute('aria-label', w.title || 'Window');
      w.entry.setAttribute('data-title', w.title || 'Window');
      w.entry.setAttribute('data-tip', w.title || 'Window');
    }
    if (activeName && w === active()) { activeName.textContent = w.title; }
  }

  // The page of MatOS about the app in the window (its state, what an engine keeps and for whom): the info button in the bar, "About …" in the menus. It
  // opens beside the app, in a window of its own.
  function setAbout(w, path) {
    w.about = ownPath(path || '');
    if (!w.aboutBtn) { return; }
    var text = aboutText(w.title);
    w.aboutBtn.hidden = !w.about;
    w.aboutBtn.setAttribute('aria-label', text);
    w.aboutBtn.setAttribute('title', text);
  }
  function aboutText(name) { return 'About ' + (name || 'this app'); }
  function openAbout(w) { if (w && w.about) { open(w.about, { title: aboutText(w.title), source: w.source && body.contains(w.source) ? w.source : null }); } }

  // The dock is the taskbar: a window whose app has no icon there gets one for as long as it is open.
  var dockOpen = null;
  var dockSep = null;
  function addEntry(w) {
    if (!dock) { return; }
    if (!dockOpen) {
      dockSep = document.createElement('span');
      dockSep.className = 'os-dock__sep';
      dockSep.setAttribute('aria-hidden', 'true');
      dockOpen = document.createElement('div');
      dockOpen.className = 'os-dock__open';
      dock.appendChild(dockSep);
      dock.appendChild(dockOpen);
    }
    var b = document.createElement('button');
    b.type = 'button';
    b.className = 'os-dock__app os-dock__win is-running';
    b.setAttribute('data-win-id', String(w.id));
    // in a taskbar in the order the windows were opened, whichever gets its button now; a button that is there never moves (it would lose its focus)
    var next = shape().buttons ? wins.filter(function (o) { return o.entry && o.id > w.id; }).sort(function (x, y) { return x.id - y.id; })[0] : null;
    dockOpen.insertBefore(b, next ? next.entry : null);
    w.entry = b;
    dockSep.hidden = false;
    if (!reduced && !restoring && b.animate) { b.animate([{ transform: 'scale(.3)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 240, easing: 'cubic-bezier(.2, .9, .25, 1)' }); }
  }
  function removeEntry(w) {
    if (w.entry) { w.entry.remove(); w.entry = null; }
    if (dockSep) { dockSep.hidden = !dockOpen.firstElementChild; }
  }
  // The dock changed (an app kept there or taken out of it, a refresh, another look): the first window of an app kept there has no icon of its own, every other
  // one has. In a taskbar with the names of the windows (Retro) every window has its button, and the apps kept there only start it.
  function reconcileEntries() {
    var first = {};
    wins.forEach(function (w) {
      if (w.leaving) { return; }
      var want = shape().buttons || !(!first[w.app] && pinned(w.app));
      first[w.app] = true;
      if (want && !w.entry) { addEntry(w); setTitle(w, w.title); setIcon(w, w.source && body.contains(w.source) ? w.source : sourceOf(w.app)); }
      if (!want && w.entry) { removeEntry(w); }
    });
  }

  function markRunning(top) {
    var open = {};
    wins.forEach(function (w) { if (!w.leaving) { open[w.app] = true; } });
    $$('[data-window]').forEach(function (el) {
      if ((!el.classList.contains('os-app') && !el.classList.contains('os-dock__app')) || (dockSpare && dockSpare.contains(el))) { return; }
      var app = el.getAttribute('data-window');
      el.classList.toggle('is-running', !!open[app]);
      el.classList.toggle('is-front', !!top && top.app === app);
    });
  }

  function pathOf(w) {
    try {
      var loc = w.frame.contentWindow && w.frame.contentWindow.location;
      if (loc && loc.href !== 'about:blank' && loc.origin === location.origin) { return loc.pathname + loc.search; }
    } catch (e) { /* another origin */ }
    return null;
  }

  // The address names the page of the window in front; without one it is the home screen. The first window adds a step for the browser's Back
  // (which shows the desktop again); after that the address only follows. Until the address the page was loaded with has been read (fromAddress at the
  // start), no window is no reason to drop it: a new tab with a bookmarked #/... has no windows to restore, and the window it names opens next.
  var addressRead = false;
  function address(top, push) {
    var want = top ? '#' + (pathOf(top) || top.start) : '';
    if (location.hash === want) { return; }
    if (!want) { if (addressRead) { history.replaceState(null, '', location.pathname + location.search); } return; }
    if (push && !location.hash) { history.pushState({ os: 1 }, '', want); } else { history.replaceState({ os: 1 }, '', want); }
  }

  // The windows of this tab, so that a reload of the home screen brings them back.
  function persist() {
    if (restoring) { return; }
    try {
      sessionStorage.setItem(OPEN, JSON.stringify(wins.filter(function (w) { return !w.leaving; }).map(function (w) {
        return { app: w.app, start: w.start, url: pathOf(w) || w.url, title: w.title, name: w.name, rect: w.rect, mode: w.mode, min: w.min, z: w.z };
      })));
    } catch (e) { /* private mode */ }
  }

  // The taskbar (the owner's wish of 2026-11-30, the taskbar of Windows 11 the model): while a window fills the screen (any, not only the one in front) the dock is a flat bar along
  // the bottom edge (body.os-taskbar, css/os.css draws both forms and the change), and every window that fills the screen reaches down to it. Not on a phone,
  // where every window fills the screen over the dock. The windows that fill the screen take the new bottom: at once for the bar (its height is known), and
  // once the dock is back for the floating dock (its place is measured).
  function taskbarHeight() { return parseFloat(getComputedStyle(body).getPropertyValue('--os-taskbar-h')) || 54; }
  var taskbarTimer = null;
  function updateTaskbar() {
    // Any window that fills the screen and is not put away keeps the bar, not only the one in front: opening a second app over it does not take the bar away.
    var on = barBelow() || !phone.matches && wins.some(function (w) { return w.mode === 'max' && !w.min && !w.leaving; });
    if (body.classList.contains('os-taskbar') === on) { return; }
    body.classList.toggle('os-taskbar', on);
    // the status bar and the bar of the browser take the colour of the window's bar while one fills the screen (css/os.css)
    paintChrome();
    // a window on a half takes the new bottom too: with the bar staying for a window behind it, a half beside or over it reaches down to the bar
    var settle = function () { wins.forEach(function (w) { if ((w.mode === 'max' || w.mode === 'left' || w.mode === 'right') && !w.leaving) { place(w, !w.min && !restoring); } }); };
    clearTimeout(taskbarTimer);
    if (on) { settle(); } else { taskbarTimer = setTimeout(settle, reduced ? 0 : 360); }
  }

  // After every change: which window is in front, the dots in the dock, the address, what is kept.
  function sync(push) {
    updateTaskbar();
    var top = active();
    wins.forEach(function (w) {
      w.el.classList.toggle('is-active', w === top);
      if (w.entry) { w.entry.classList.toggle('is-front', w === top); }
    });
    body.classList.toggle('os-has-window', !!top);
    paintChrome();
    if (activeName) { activeName.textContent = top ? top.title : ''; }
    renderBar();
    markRunning(top);
    address(top, push);
    persist();
  }

  // The look of the home screen is the look of the windows too, and it changes in place: every window finds its place in the new shape of the screen.
  function setLook(look) {
    if (lookNow() === look) { return; }
    closeMenus();
    if (look === 'matos') { html.removeAttribute('data-os-look'); } else { html.setAttribute('data-os-look', look); }
    wins.forEach(syncTheme);
    reshape();
  }
  // Another shape of the bars (a look, a phone turned on its side): the taskbar, the buttons of the windows, their menus and their places.
  function reshape() {
    reconcileEntries();
    sync();
    paintChrome();
    wins.forEach(function (w) { clampRect(w.rect); place(w); });
    window.dispatchEvent(new Event('resize'));
  }

  // The theme and the look of the home screen are the ones of the windows.
  function syncTheme(w) {
    var doc;
    try { doc = w.frame.contentDocument; } catch (e) { return; }
    if (!doc || !doc.documentElement || !pathOf(w)) { return; }
    var t = html.getAttribute('data-theme');
    if (t) { doc.documentElement.setAttribute('data-theme', t); } else { doc.documentElement.removeAttribute('data-theme'); }
    var look = html.getAttribute('data-os-look');
    if (look) { doc.documentElement.setAttribute('data-os-look', look); } else { doc.documentElement.removeAttribute('data-os-look'); }
  }
  new MutationObserver(function () { wins.forEach(syncTheme); paintChrome(); }).observe(html, { attributes: true, attributeFilter: ['data-theme'] });

  // The bar of the browser, and the title bar of MatOS installed as an app, take the colour of the status bar (--os-chrome in css/os.css: light, dark, and
  // on a phone the colour of the window that fills the screen), so the two read as one bar. _Head writes the first colour (one per scheme while the theme is
  // System); from here on one <meta name="theme-color"> without a media query follows the theme, the scheme of the device and the windows.
  var chromeMeta = null;
  function paintChrome() {
    var colour = getComputedStyle(body).getPropertyValue('--os-chrome').trim();
    if (!colour) { return; }
    if (!chromeMeta) {
      $$('meta[name="theme-color"]').forEach(function (m) { m.parentNode.removeChild(m); });
      chromeMeta = document.createElement('meta');
      chromeMeta.setAttribute('name', 'theme-color');
      document.head.appendChild(chromeMeta);
    }
    if (chromeMeta.getAttribute('content') !== colour) { chromeMeta.setAttribute('content', colour); }
  }
  var darkScheme = window.matchMedia('(prefers-color-scheme: dark)');
  if (darkScheme.addEventListener) { darkScheme.addEventListener('change', paintChrome); }
  if (phone.addEventListener) { phone.addEventListener('change', function () { if (SHAPES[lookNow()] && SHAPES[lookNow()].below) { reshape(); } else { paintChrome(); } }); }
  paintChrome();

  // Fitted again to the screen: the insets of the device (the safe area of a notch, the clock of a phone, an installed app drawn edge to edge) and the height
  // of the screen are not always final when an installed app paints first (an app started from the home screen of a phone, or brought back), and a browser
  // may keep what it measured then until something changes the style of the page. The class os-refit asks for the styles of the page anew (css/os.css), the
  // windows take their places in the new area, and the bar of the browser its colour.
  var refitting = 0;
  function refit() {
    if (refitting) { return; }
    refitting = requestAnimationFrame(function () {
      body.classList.add('os-refit');
      requestAnimationFrame(function () {
        body.classList.remove('os-refit');
        refitting = 0;
        wins.forEach(function (w) { clampRect(w.rect); place(w); });
        paintChrome();
      });
    });
  }
  window.addEventListener('pageshow', refit);
  window.addEventListener('orientationchange', refit);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) { refit(); } });
  if (window.visualViewport) { window.visualViewport.addEventListener('resize', refit); }
  var standalone = window.matchMedia('(display-mode: standalone)');
  if (standalone.addEventListener) { standalone.addEventListener('change', refit); }
  if (document.fonts && document.fonts.ready) { document.fonts.ready.then(refit); }

  function create(app, url, opts) {
    var el = template.content.firstElementChild.cloneNode(true);
    var w = {
      id: ++seq, app: app, start: opts.start || url, url: url, el: el,
      frame: $('.os-window__frame', el), titleEl: $('[data-win-title]', el), iconEl: $('[data-win-icon]', el), backBtn: $('[data-win-back]', el), aboutBtn: $('[data-win-about]', el),
      stack: [], tab: null, source: opts.source || null, title: '', name: windowName(app) || opts.name || null, min: false, leaving: false, z: 0, entry: null, anim: null,
      mode: 'normal', rect: null,
    };
    var kept = opts.rect ? { rect: opts.rect, mode: opts.mode } : remembered(app);
    w.rect = kept ? kept.rect : defaultRect();
    w.mode = kept ? validMode(kept.mode) : 'normal';
    // A window never opens exactly on another one: a step down and to the right, like a stack of paper.
    if (!opts.rect && w.mode === 'normal') {
      for (var n = 0; n < 8 && wins.some(function (o) { return !o.min && !o.leaving && o.mode === 'normal' && Math.abs(o.rect.x - w.rect.x) < 10 && Math.abs(o.rect.y - w.rect.y) < 10; }); n++) {
        w.rect.x += 30;
        w.rect.y += 30;
      }
      // A new window that was stepped down ends above the dock, as the first one does (a place the person chose is kept as it was).
      var room = area();
      if (!kept && w.rect.y + w.rect.h > room.bottom) { w.rect.h = Math.max(MINH, room.bottom - w.rect.y); }
    }
    clampRect(w.rect);
    el.id = 'os-window-' + w.id;
    w.frame.setAttribute('name', 'os-window-' + w.id);
    var first = !windowOf(app);
    wins.push(w);
    layer.appendChild(el);
    if (shape().buttons || !(first && pinned(app))) { addEntry(w); }
    setTitle(w, w.name || opts.title || '');
    setIcon(w, opts.source || sourceOf(app));
    place(w);

    // Every page that loads in the window: its title, whether Back has somewhere to go, the address, the theme.
    w.frame.addEventListener('load', function () {
      // (the empty document a new frame has before its page: nothing loaded yet)
      if (blankFrame(w)) { return; }
      loaded(w);
      // its menus in the status bar: forgotten, and the new page asked (an app of another origin too)
      askMenus(w);
      var path = pathOf(w);
      if (!path) { return; }
      var s = w.stack;
      if (s.length > 1 && s[s.length - 2] === path) { s.pop(); } else if (s[s.length - 1] !== path) { s.push(path); }
      w.backBtn.disabled = s.length < 2;
      var doc = w.frame.contentDocument;
      if (doc) {
        // (a launcher's window keeps the launcher's name, whatever page of the app it shows)
        setTitle(w, w.name || (doc.title || '').split(' · ')[0].replace(instance, '').trim() || w.title);
        var ext = doc.querySelector('[data-window-tab]');
        w.tab = ext ? ext.getAttribute('data-window-tab') : null;
        setAbout(w, ext ? ext.getAttribute('data-window-about') : null);
        syncTheme(w);
        // A press inside the page brings its window to the front.
        doc.addEventListener('pointerdown', function () { closeMenus(); if (active() !== w && !w.min && !w.leaving) { show(w); } }, true);
      }
      if (w === active()) { address(w, false); }
      persist();
      // A page in a window may have read or cleared notifications (the center): the bell follows.
      bell();
      if (!restoring && s.length > 1) { refreshIn(1500); }
    });
    w.frame.setAttribute('src', url);
    setLoading(w, 'open');

    if (opts.min) {
      w.min = true;
      el.hidden = true;
    } else {
      w.z = opts.z || (zTop += 2);
      zTop = Math.max(zTop, w.z);
      el.style.zIndex = String(w.z);
      if (!restoring) {
        var from = opts.source && body.contains(opts.source) && opts.source.getClientRects().length ? centre(opts.source) : originOf(w);
        animateWin(w, from ? 'is-opening' : 'is-appearing', from);
      }
    }
    return w;
  }

  // Brings a window to the front (back on the screen when it was put away).
  function show(w, opts) {
    var was = w.min;
    w.min = false;
    w.el.hidden = false;
    w.z = (zTop += 2);
    w.el.style.zIndex = String(w.z);
    if (was) {
      place(w);
      var from = originOf(w);
      animateWin(w, from ? 'is-opening' : 'is-appearing', from);
    }
    sync(!(opts && opts.fromAddress));
    try { w.frame.focus({ preventScroll: true }); } catch (e) { /* the frame may not take the focus yet */ }
  }

  // Opens a page: the window its app has already comes to the front (as it is, or on that page with navigate), else a new one.
  function open(url, opts) {
    opts = opts || {};
    closeMenus();
    closeFolders();
    closeDrawer('open');
    var app = opts.app || url;
    var w = opts.fresh ? null : windowOf(app);
    if (w) {
      if (opts.navigate && (pathOf(w) || w.url) !== url) { w.url = url; w.frame.setAttribute('src', url); setLoading(w, 'nav'); }
      if (opts.source) { w.source = opts.source; launch(opts.source); }
      show(w, opts);
      return w;
    }
    if (opts.source) { launch(opts.source); }
    w = create(app, url, opts);
    sync(!opts.fromAddress);
    return w;
  }

  // ------------------------------------------------------------------ a window that loads (the owner's wish of 2026-12-01: "one does not see that it does something")

  // Opening: the icon of the app over the empty window, in a ring that turns (no motion: still), at once. A page that loads in a window that shows one already
  // (a link in it, Back, Reload, a page of a menu): a thin bar under the bar of the window. A page of MatOS says when it leaves (js/window-mode.js, the message
  // mv-loading), an app of another address only when it has loaded (the frame's load); an app is opened through Apps/Open, whose load waits for the app in
  // it, its sign-in at MatIdentity included. After a while it says "Still loading" and offers Reload and Open in a new tab; a page that could not be loaded
  // (no answer: the browser's error page, which this MatOS cannot read) says so instead of an empty window.
  var SLOW_MS = 10000;
  function loadingParts(w) {
    if (!w.loadEl) {
      w.loadEl = $('[data-win-loading]', w.el);
      w.progressEl = $('[data-win-progress]', w.el);
    }
    return w.loadEl;
  }
  function blankFrame(w) {
    try { return w.frame.contentWindow.location.href === 'about:blank'; } catch (e) { return false; }
  }
  function loadText(w, text, actions) {
    var box = loadingParts(w);
    if (!box) { return; }
    $('[data-win-loading-text]', box).textContent = text;
    $('[data-win-loading-actions]', box).hidden = !actions;
  }
  // kind: 'open' (the window shows nothing yet) or 'nav' (it shows the page before).
  // soft: an app said it leaves its page. It may stay after all (a download, a question answered with No), so the bar just ends instead of "Still loading".
  function setLoading(w, kind, soft) {
    var box = loadingParts(w);
    if (!box) { return; }
    clearTimeout(w.loadTimer);
    w.loading = kind;
    w.el.classList.add('is-loading');
    box.classList.remove('is-slow', 'is-failed');
    var pic = $('[data-win-loading-icon]', box);
    pic.innerHTML = '';
    if (w.iconEl.firstElementChild) { pic.appendChild(w.iconEl.firstElementChild.cloneNode(true)); }
    loadText(w, w.title ? 'Loading ' + w.title + '…' : 'Loading…', false);
    box.hidden = kind !== 'open';
    w.progressEl.hidden = false;
    w.loadTimer = setTimeout(function () {
      if (!w.loading || w.leaving) { return; }
      if (soft) { w.loading = null; w.el.classList.remove('is-loading'); w.progressEl.hidden = true; return; }
      box.hidden = false;
      box.classList.add('is-slow');
      loadText(w, (w.title ? w.title + ' is still loading' : 'Still loading') + '. It may take a moment, or try again.', true);
    }, SLOW_MS);
  }
  function loaded(w) {
    var box = loadingParts(w);
    if (!box) { return; }
    clearTimeout(w.loadTimer);
    w.loading = null;
    w.el.classList.remove('is-loading');
    w.progressEl.hidden = true;
    // every window shows a page of this MatOS (an app through Apps/Open): one it cannot read is the browser's own page of an error
    if (!pathOf(w)) {
      box.hidden = false;
      box.classList.remove('is-slow');
      box.classList.add('is-failed');
      loadText(w, (w.title || 'The page') + ' could not be loaded. Check the connection to ' + instance + ', then try again.', true);
      return;
    }
    box.hidden = true;
    box.classList.remove('is-slow', 'is-failed');
  }
  // A click on an icon is never ignored: it gives a short bounce, like the dock of a Mac (no motion: it dims a moment), also while the window takes a moment.
  function launch(el) {
    var pic = el && (el.querySelector('.os-app__icon') || (el.matches && el.matches('.os-dock__app, .os-dock__win') ? el : null));
    if (!pic || !body.contains(pic)) { return; }
    pic.classList.remove('is-launching');
    void pic.offsetWidth;
    pic.classList.add('is-launching');
    var done = function () { pic.classList.remove('is-launching'); pic.removeEventListener('animationend', done); };
    pic.addEventListener('animationend', done);
    setTimeout(done, 900);
  }

  // Puts a window away: the app stays as it is, its icon in the dock brings it back.
  function minimize(w) {
    if (w.min || w.leaving) { return; }
    var from = originOf(w);
    w.min = true;
    sync(false);
    animateWin(w, from ? 'is-closing' : 'is-leaving', from, function () { if (w.min) { w.el.hidden = true; } });
    var back = w.entry || pinned(w.app) || w.source;
    if (back && body.contains(back) && !active()) { try { back.focus({ preventScroll: true }); } catch (e) { /* no focus */ } }
  }
  function showDesktop() { wins.slice().forEach(minimize); }

  function close(w) {
    if (w.leaving) { return; }
    var wasMin = w.min;
    w.leaving = true;
    var gone = function () {
      w.el.remove();
      wins.splice(wins.indexOf(w), 1);
      sync(false);
    };
    removeEntry(w);
    sync(false);
    if (wasMin) { gone(); } else { animateWin(w, 'is-leaving', null, gone); }
    var next = active();
    if (next) { try { next.frame.focus({ preventScroll: true }); } catch (e) { /* no focus */ } }
  }
  function closeAll() { wins.slice().forEach(close); }

  function goBack(w) { try { w.frame.contentWindow.history.back(); } catch (e) { /* nothing to go back to */ } }
  function reloadWindow(w) {
    // a page that could not be loaded (the browser's error page) is asked for again from its address
    var failed = w.loadEl && w.loadEl.classList.contains('is-failed');
    setLoading(w, failed ? 'open' : 'nav');
    if (failed) { w.frame.setAttribute('src', w.stack[w.stack.length - 1] || w.url); return; }
    try { w.frame.contentWindow.location.reload(); } catch (e) { w.frame.setAttribute('src', w.frame.getAttribute('src')); }
  }
  function windowInTab(w) { window.open(w.tab || pathOf(w) || w.url, '_blank', 'noopener'); }
  function setMode(w, mode) {
    if (w.min) { show(w); }
    w.mode = w.mode === mode ? 'normal' : mode;
    if (w.mode === 'normal') { clampRect(w.rect); }
    updateTaskbar();
    place(w, true);
    remember(w);
    persist();
  }

  layer.addEventListener('click', function (e) {
    var b = e.target.closest('button');
    var el = e.target.closest('.os-window');
    var w = el ? byEl(el) : null;
    if (!b || !w) { return; }
    if (b.hasAttribute('data-win-close')) { close(w); }
    else if (b.hasAttribute('data-win-min')) { minimize(w); }
    else if (b.hasAttribute('data-win-max')) { setMode(w, 'max'); }
    else if (b.hasAttribute('data-win-back')) { goBack(w); }
    else if (b.hasAttribute('data-win-reload')) { reloadWindow(w); }
    else if (b.hasAttribute('data-win-tab')) { windowInTab(w); }
    else if (b.hasAttribute('data-win-about')) { openAbout(w); }
    else if (b.hasAttribute('data-win-menu')) {
      // the menus of the window on a phone: the click must not reach the document, which closes the menus
      e.stopPropagation();
      if (barOpen && barOpen.w === w && barOpen.index < 0) { closeMenus(); } else { closeMenus(); openWindowMenus(w, b); }
    }
  });
  layer.addEventListener('dblclick', function (e) {
    var bar = e.target.closest('.os-window__bar');
    if (!bar || e.target.closest('button') || phone.matches) { return; }
    var w = byEl(bar.closest('.os-window'));
    if (w) { setMode(w, 'max'); }
  });

  // ------------------------------------------------------------------ moving and sizing a window

  function setSnap(mode) {
    if (!mv || mv.snap === mode) { return; }
    mv.snap = mode;
    if (!snapEl) { return; }
    var r = mode ? modeRect(mode) : null;
    if (!r) { snapEl.hidden = true; return; }
    snapEl.style.left = r.x + 'px';
    snapEl.style.top = r.y + 'px';
    snapEl.style.width = r.w + 'px';
    snapEl.style.height = r.h + 'px';
    snapEl.style.zIndex = String(mv.w.z - 1);
    snapEl.hidden = false;
  }
  function beginMove(e) {
    var w = mv.w;
    mv.started = true;
    if (w.mode !== 'normal') {
      // Dragged out of the full screen or a half: its own size again, under the pointer. Sized there: from what is seen.
      var seen = modeRect(w.mode);
      if (mv.kind === 'move') {
        w.rect.x = Math.round(e.clientX - w.rect.w * ((e.clientX - seen.x) / seen.w));
        w.rect.y = seen.y;
      } else {
        w.rect = seen;
      }
      w.mode = 'normal';
      updateTaskbar();
      place(w);
    }
    mv.r0 = { x: w.rect.x, y: w.rect.y, w: w.rect.w, h: w.rect.h };
    mv.x0 = e.clientX;
    mv.y0 = e.clientY;
    body.classList.add('os-moving');
    body.setAttribute('data-os-moving', mv.kind);
    w.el.classList.remove('is-settling');
    closeMenus();
  }
  function endMove() {
    var m = mv;
    mv = null;
    if (!m || !m.started) { return; }
    var w = m.w;
    if (m.snap) { w.mode = m.snap; } else { clampRect(w.rect); }
    updateTaskbar();
    if (snapEl) { snapEl.hidden = true; }
    place(w, true);
    body.classList.remove('os-moving');
    body.removeAttribute('data-os-moving');
    remember(w);
    persist();
  }

  layer.addEventListener('pointerdown', function (e) {
    var el = e.target.closest('.os-window');
    var w = el ? byEl(el) : null;
    if (!w || w.leaving) { return; }
    if (w !== active()) { show(w); }
    if (mv || phone.matches || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
    var grip = e.target.closest('[data-win-resize]');
    var bar = e.target.closest('.os-window__bar');
    if (!grip && (!bar || e.target.closest('button'))) { return; }
    mv = { w: w, id: e.pointerId, kind: grip ? grip.getAttribute('data-win-resize') : 'move', x0: e.clientX, y0: e.clientY, started: false, snap: null };
    if (grip) { e.preventDefault(); beginMove(e); }
  });
  document.addEventListener('pointermove', function (e) {
    if (!mv || e.pointerId !== mv.id) { return; }
    if (!mv.started) {
      if (Math.abs(e.clientX - mv.x0) + Math.abs(e.clientY - mv.y0) < 5) { return; }
      beginMove(e);
    }
    e.preventDefault();
    var dx = e.clientX - mv.x0;
    var dy = e.clientY - mv.y0;
    var r = mv.w.rect;
    var r0 = mv.r0;
    var a = area();
    var k = mv.kind;
    if (k === 'move') {
      r.x = r0.x + dx;
      r.y = Math.max(a.top, Math.min(r0.y + dy, lowest(a)));
      setSnap(e.clientY <= a.top + 3 ? 'max' : e.clientX <= 6 ? 'left' : e.clientX >= window.innerWidth - 7 ? 'right' : null);
    } else {
      if (k.indexOf('e') !== -1) { r.w = Math.max(MINW, r0.w + dx); }
      if (k.indexOf('s') !== -1) { r.h = Math.max(MINH, r0.h + dy); }
      if (k.indexOf('w') !== -1) { var nw = Math.max(MINW, r0.w - dx); r.x = r0.x + r0.w - nw; r.w = nw; }
      if (k.indexOf('n') !== -1) { var top = Math.min(Math.max(a.top, r0.y + dy), r0.y + r0.h - MINH); r.h = r0.y + r0.h - top; r.y = top; }
    }
    place(mv.w);
  }, { passive: false });
  document.addEventListener('pointerup', function (e) { if (mv && e.pointerId === mv.id) { endMove(); } });
  document.addEventListener('pointercancel', function (e) { if (mv && e.pointerId === mv.id) { endMove(); } });

  // Another size of the browser: every window keeps its bar on the screen, and a full one stays full.
  window.addEventListener('resize', function () {
    updateTaskbar();
    wins.forEach(function (w) { clampRect(w.rect); place(w); });
  });

  // A click into a page of another address (an installed app) tells nothing; the frame that took the focus does.
  window.addEventListener('blur', function () {
    setTimeout(function () {
      var f = document.activeElement;
      if (!f || f.tagName !== 'IFRAME') { return; }
      var el = f.closest('.os-window');
      var w = el ? byEl(el) : null;
      closeMenus();
      if (w && w !== active() && !w.min && !w.leaving) { show(w); }
    }, 0);
  });

  // The dock's icon of a window: to the front, or away when it is in front.
  document.addEventListener('click', function (e) {
    var entry = e.target.closest ? e.target.closest('.os-dock__win') : null;
    var w = entry ? byId(entry.getAttribute('data-win-id')) : null;
    if (!w) { return; }
    closeDrawer('open');
    if (w === active()) { minimize(w); } else { show(w); }
  });

  // A path of this MatOS only, never another address (//host, /\host, and /<tab>/host: the address parser drops tabs and line breaks, so a control
  // character or a backslash is refused outright). The path is resolved against this page and kept only when it stays on this origin; what opens is the
  // resolved path, never the raw string. Null for anything else.
  function ownPath(path) {
    if (typeof path !== 'string' || path.charAt(0) !== '/' || /[\u0000-\u001F\u007F\\]/.test(path)) { return null; }
    var u;
    try { u = new URL(path, location.href); } catch (err) { return null; }
    return u.origin === location.origin ? u.pathname + u.search + u.hash : null;
  }

  // A page in a window asks to go home (a link to /): its window is put away; a page that landed on the home screen closes its window.
  // A page in a window asks for a window of its own (mv-open, a link with data-window there): it opens beside it. Only from this origin and from a frame
  // of one of the windows.
  // A page in a window names the saved wallpaper (mv-wallpaper) and the saved look (mv-look; both the page Account): the home screen takes them at once, it
  // never reloads by itself.
  window.addEventListener('message', function (e) {
    if (e.origin !== location.origin || !e.data || (e.data.type !== 'mv-home' && e.data.type !== 'mv-open' && e.data.type !== 'mv-wallpaper' && e.data.type !== 'mv-look' && e.data.type !== 'mv-loading')) { return; }
    var w = wins.filter(function (o) { return o.frame.contentWindow === e.source; })[0];
    if (!w) { return; }
    // A page of the window leaves for the next one (a link, a form, Back), or the app in Apps/Open reloads (on: false when it has): the bar under the bar.
    if (e.data.type === 'mv-loading') {
      if (e.data.on === false) { if (w.loading === 'nav') { loaded(w); } } else if (!w.loading) { setLoading(w, 'nav', e.data.soft === true); }
      return;
    }
    if (e.data.type === 'mv-look') {
      if (typeof e.data.id === 'string' && Object.prototype.hasOwnProperty.call(SHAPES, e.data.id)) { setLook(e.data.id); }
      return;
    }
    if (e.data.type === 'mv-wallpaper') {
      var desk = document.querySelector('.os-desktop');
      if (!desk || typeof e.data.id !== 'string' || !/^[a-z0-9-]{1,40}$/.test(e.data.id)) { return; }
      desk.setAttribute('data-wallpaper', e.data.id);
      document.body.classList.toggle('os-desktop--dark-wall', e.data.dark === true);
      return;
    }
    if (e.data.type === 'mv-open') {
      var url = ownPath(e.data.url);
      if (!url) { return; }
      open(url, { title: typeof e.data.title === 'string' ? e.data.title : '' });
      return;
    }
    if (e.data.close) { close(w); } else { minimize(w); }
  });

  // The browser's Back and Forward, and an address with a window in it (#/Store).
  function fromAddress() {
    // Back with the drawer open closes it (as on a phone); the step the drawer took itself away is no step of the windows
    if (drawerPop) { drawerPop = false; return; }
    // the notification center (js/os-notify.js): Back closes its panel, and the step it took away itself is no step of the windows
    if (window.MatOSNotify && window.MatOSNotify.back()) { return; }
    if (drawerOpen()) { closeDrawer('back'); return; }
    // the same for the panel MatOS
    if (centerPop) { centerPop = false; return; }
    if (centerOpen()) { closeCenter('back'); return; }
    var h = location.hash;
    if (h.length > 2 && h.charAt(1) === '/') {
      var path;
      try { path = decodeURIComponent(h.slice(1)); } catch (e) { return; }
      // a path of this MatOS only, never another address
      path = ownPath(path);
      if (!path) { return; }
      // the windows' paths in the same form as the address (decoded): a launcher's window is /Apps/Open?id=&path=%2F..., the address of it reads path=/...
      var same = function (p) {
        if (!p) { return false; }
        try { return ownPath(decodeURIComponent(p)) === path; } catch (e) { return p === path; }
      };
      var w = wins.filter(function (o) { return !o.leaving && (same(pathOf(o)) || same(o.url) || same(o.start)); })[0];
      if (!w) {
        // a new window takes the key of the icon that names this page (its data-window as written, path=%2F...), so a launcher's window gets the launcher's name
        // and picture, and a click on the launcher later finds it instead of opening a second one (a bookmarked address, Forward after the window was closed)
        var named = $$('[data-window]').filter(function (a) { return same(a.getAttribute('data-window')); })[0];
        open(named ? named.getAttribute('data-window') : path, { fromAddress: true, title: '' });
      } else if (w !== active()) { show(w, { fromAddress: true }); }
    } else if (active()) {
      showDesktop();
    }
  }
  window.addEventListener('popstate', fromAddress);

  // The windows this tab had before a reload.
  function restoreWindows() {
    var kept = [];
    try { kept = JSON.parse(sessionStorage.getItem(OPEN) || '[]'); } catch (e) { kept = []; }
    if (!Array.isArray(kept)) { return; }
    restoring = true;
    kept.filter(function (k) { return k && typeof k.app === 'string' && typeof k.url === 'string' && k.url.charAt(0) === '/' && k.url.charAt(1) !== '/' && k.url.charAt(1) !== '\\'; })
      .sort(function (a, b) { return (a.z || 0) - (b.z || 0); })
      .slice(0, 12)
      .forEach(function (k) {
        create(k.app, k.url, { start: typeof k.start === 'string' ? k.start : k.url, title: typeof k.title === 'string' ? k.title : '', name: typeof k.name === 'string' && k.name ? k.name : null, rect: validRect(k.rect) || defaultRect(), mode: validMode(k.mode), min: !!k.min });
      });
    restoring = false;
    sync(false);
  }

  // ------------------------------------------------------------------ the home screen refreshes itself, and the windows stay

  // What changes by itself (the state of the apps, the values of the widgets) is fetched and put in place of the things; a reload would take the
  // windows with it. Not while the person edits or drags, and never under a menu or a folder that is open (later(false): try again soon).
  // The home screen says how often while something runs (data-autorefresh); a page that loads in a window (an install has begun, an app was
  // removed) asks for it once.
  var refreshTimer = null;
  function refreshIn(ms) {
    clearTimeout(refreshTimer);
    refreshTimer = setTimeout(function () {
      refreshTimer = null;
      refresh(function (done) {
        var every = pagesEl ? parseInt(pagesEl.getAttribute('data-autorefresh'), 10) : 0;
        if (!done) { refreshIn(3000); } else if (every > 0) { refreshIn(every); }
      });
    }, ms);
  }
  function refresh(later) {
    // (a save still to be sent would be undone by what the server has now)
    var busy = function () { return editing || !!drag || !!appMenu || !!saveTimer || $$('.os-folder').some(function (f) { return !f.hidden; }) || (!!gallery && !gallery.hidden) || (!!drawer && !drawer.hidden); };
    if (!pagesEl) { later(true); return; }
    if (busy() || document.hidden) { later(false); return; }
    inflight.then(function () { return fetch(location.pathname + location.search, { credentials: 'same-origin', headers: { 'Accept': 'text/html' } }); })
      .then(function (r) {
        // Signed out meanwhile (the answer is the sign-in page): the tab goes there.
        if (r.redirected) { location.reload(); return null; }
        return r.ok ? r.text() : '';
      })
      .then(function (text) {
        if (text === null) { return; }
        if (busy()) { later(false); return; }
        var doc = new DOMParser().parseFromString(text, 'text/html');
        var fresh = doc.querySelector('[data-os-pages]');
        if (!fresh) { later(true); return; }
        var now = currentPage();
        pagesEl.innerHTML = fresh.innerHTML;
        if (fresh.hasAttribute('data-os-default')) { pagesEl.setAttribute('data-os-default', ''); } else { pagesEl.removeAttribute('data-os-default'); }
        keepOrder();
        if (fresh.hasAttribute('data-autorefresh')) { pagesEl.setAttribute('data-autorefresh', fresh.getAttribute('data-autorefresh')); } else { pagesEl.removeAttribute('data-autorefresh'); }
        var freshHidden = doc.querySelector('[data-os-hidden]');
        if (hiddenBox && freshHidden) { hiddenBox.innerHTML = freshHidden.innerHTML; }
        var freshSpare = doc.querySelector('[data-os-spare]');
        if (spareBox && freshSpare) { spareBox.innerHTML = freshSpare.innerHTML; }
        var freshGallery = doc.querySelector('[data-os-gallery-list]');
        var galleryList = gallery ? $('[data-os-gallery-list]', gallery) : null;
        if (galleryList && freshGallery) { galleryList.innerHTML = freshGallery.innerHTML; }
        var freshFolders = doc.querySelector('[data-os-folders]');
        if (foldersBox && freshFolders) { foldersBox.innerHTML = freshFolders.innerHTML; }
        $$('.os-folder').forEach(function (f) {
          var same = f.id && !f.hasAttribute('data-folder-key') ? doc.getElementById(f.id) : null;
          if (same) { f.innerHTML = same.innerHTML; }
        });
        // the dock: what the person keeps there with the state of each app now, and what else could be kept
        var freshDock = doc.querySelector('.os-dock');
        var freshKept = doc.querySelector('[data-os-dock]');
        var freshSpare = doc.querySelector('[data-os-dockable]');
        if (dock && freshDock && dockKept && freshKept && dockSpare && freshSpare) {
          dockKept.innerHTML = freshKept.innerHTML;
          dockSpare.innerHTML = freshSpare.innerHTML;
          if (freshDock.hasAttribute('data-dock-custom')) { dock.setAttribute('data-dock-custom', ''); } else { dock.removeAttribute('data-dock-custom'); }
          markDock();
          reconcileEntries();
        }
        paintFolders();
        var busyOld = $('.os-status__busy');
        var busyNow = doc.querySelector('.os-status__busy');
        if (busyOld) { busyOld.remove(); }
        var end = $('.os-status__end');
        if (busyNow && end) { end.insertBefore(document.importNode(busyNow, true), end.firstChild); }
        flow();
        goToPage(Math.min(now, pages().length - 1), false);
        updateDots();
        markRunning(active());
        tick();
        later(true);
      }).catch(function () { later(true); });
  }
  // for js/os-notify.js: the notification center closes what is open (a menu, the drawer, a folder, the gallery, the panel MatOS) before its panel opens; the
  // drawer and the panel MatOS hand their step in the history over (no history.back(), whose popstate would close the new panel); true when one did, for the
  // notification center to take that step over
  window.MatOSOs = {
    refresh: refresh,
    closeOverlays: function () {
      var handed = false;
      try { handed = !!history.state && ((drawerOpen() && !!history.state.osDrawer) || (centerOpen() && !!history.state.osCenter)); } catch (e) { handed = false; }
      closeMenus(); closeDrawer('open'); closeFolders(); closeGallery(); closeCenter('open');
      return handed;
    },
  };

  // ------------------------------------------------------------------ the pages of the home screen

  var pagesEl = $('[data-os-pages]');
  var dotsEl = $('[data-os-dots]');
  var hiddenBox = $('[data-os-hidden]');
  var editbar = $('[data-os-editbar]');
  var editing = false;
  var drag = null;
  var thing = '.os-page > [data-home-key]';

  function pages() { return pagesEl ? $$('.os-page', pagesEl) : []; }
  function things(root) { return $$(':scope > [data-home-key]', root); }
  function keyOf(el) { return el.getAttribute('data-home-key'); }
  function nameOf(el) { return el.getAttribute('data-home-name') || el.getAttribute('data-title') || ''; }

  // From the start of one page to the start of the next (the gap between them included).
  function stride() {
    var p = pages();
    if (p.length > 1) { return p[1].getBoundingClientRect().left - p[0].getBoundingClientRect().left; }
    return pagesEl.clientWidth;
  }
  function currentPage() {
    var s = stride();
    var n = pages().length;
    return s > 0 ? Math.max(0, Math.min(n - 1, Math.round(pagesEl.scrollLeft / s))) : 0;
  }
  function goToPage(i, smooth) {
    if (!pagesEl) { return; }
    pagesEl.scrollTo({ left: Math.max(0, i) * stride(), behavior: smooth && !reduced ? 'smooth' : 'auto' });
  }

  function labelPages() {
    var p = pages();
    p.forEach(function (page, i) { page.setAttribute('aria-label', 'Page ' + (i + 1) + ' of ' + p.length); });
  }
  function markEmpty() {
    pages().forEach(function (page) { page.classList.toggle('is-empty', things(page).length === 0); });
  }

  function renderDots() {
    if (!dotsEl) { return; }
    var n = pages().length;
    var now = currentPage();
    dotsEl.innerHTML = '';
    dotsEl.hidden = n < 2;
    for (var i = 0; i < n; i++) {
      var dot = document.createElement('button');
      dot.type = 'button';
      dot.className = 'os-dot';
      dot.setAttribute('role', 'tab');
      dot.setAttribute('aria-selected', i === now ? 'true' : 'false');
      dot.setAttribute('aria-label', 'Page ' + (i + 1) + ' of ' + n);
      dot.setAttribute('data-page-index', String(i));
      dotsEl.appendChild(dot);
    }
  }
  function updateDots() {
    var now = currentPage();
    $$('.os-dot', dotsEl).forEach(function (d, i) { d.setAttribute('aria-selected', i === now ? 'true' : 'false'); });
    try { sessionStorage.setItem(PAGE, String(now)); } catch (e) { /* private mode */ }
  }

  function createPage() {
    var page = document.createElement('div');
    page.className = 'os-grid os-page is-empty';
    page.setAttribute('data-page', '');
    page.setAttribute('role', 'group');
    pagesEl.appendChild(page);
    labelPages();
    renderDots();
    return page;
  }
  // ------------------------------------------------------------------ a page holds what fits on the screen: cells, where the person puts things

  // The home screen never scrolls. A page is a grid of cells (js/home-grid.js: 8, 6 or 4 columns, as many rows as the person likes); the screen shows the
  // rows that fit, and the rest continues on a page of its own right after it (data-continues), as a phone does. A thing the person put somewhere has its
  // cell (free positioning, the owner's wish of 2026-11-30: gaps stay, nothing moves up to fill them), kept per number of columns (cells, the account keeps
  // them: HomeLayout.Cells), so a phone and a large screen each keep their own arrangement. A page the person never arranged at this number of columns flows
  // as it always did: one thing after the other, in the order of the page (or the reading order of the arrangement of a larger screen), an earlier one never
  // moving for a later one. A new thing on an arranged page takes the first free cell.
  //
  // The home screen as it comes (data-os-default: the person never arranged it) keeps the order of the server, and a screen that has room left at its end
  // takes the later things that fit there before the next page begins (so a phone shows the apps on the first page and no empty band above the dots).
  function asItComes() { return !!pagesEl && pagesEl.hasAttribute('data-os-default'); }
  var order = new WeakMap();
  function keepOrder() {
    var n = 0;
    pages().forEach(function (page) { things(page).forEach(function (t) { order.set(t, n++); }); });
  }
  // The person changed something: from now on the home screen is theirs, as it is on the screen.
  function mine() { if (pagesEl) { pagesEl.removeAttribute('data-os-default'); } }

  var Grid = window.MatOSGrid;
  // The cells the person chose, per number of columns: { "8": { "a:matdo": [2, 0] } } (data-os-cells, sent back with every save).
  var cellsAll = {};
  try { cellsAll = JSON.parse((pagesEl && pagesEl.getAttribute('data-os-cells')) || '{}') || {}; } catch (e) { cellsAll = {}; }
  function cellsFor(cols) { if (!cellsAll[cols]) { cellsAll[cols] = {}; } return cellsAll[cols]; }
  // A thing without a cell anywhere goes to the first free cell (moved to another page, back on the screen, added from the drawer or the gallery).
  function forget(key) { Object.keys(cellsAll).forEach(function (cols) { delete cellsAll[cols][key]; }); }

  // The grid of the pages now: its columns, the rows a screen shows, the size of a step across and down.
  function measure() {
    var page = pages()[0];
    if (!page) { return null; }
    var cs = getComputedStyle(page);
    // (--os-cols of css/os.css: the tracks the browser reports include the columns a thing reaches into, so they cannot say it)
    var cols = parseInt(cs.getPropertyValue('--os-cols'), 10) || 8;
    var gapX = parseFloat(cs.columnGap) || 0;
    var gapY = parseFloat(cs.rowGap) || 0;
    var rowH = parseFloat(cs.gridAutoRows) || 100;
    var width = page.clientWidth - (parseFloat(cs.paddingLeft) || 0) - (parseFloat(cs.paddingRight) || 0);
    var height = page.clientHeight - (parseFloat(cs.paddingTop) || 0) - (parseFloat(cs.paddingBottom) || 0);
    // (at most 20 rows a screen: the classes os-row-N of css/os.css)
    var rows = height > rowH ? Math.min(20, Math.max(2, Math.floor((height + gapY) / (rowH + gapY)))) : Infinity;
    return { cols: cols, rows: rows, colStep: (width - gapX * (cols - 1)) / cols + gapX, rowStep: rowH + gapY };
  }
  // A thing in cells: as css/os.css spans it on this screen (a widget by its size; on a phone the widget System takes the whole width), else one.
  function spanOf(el) {
    var cs = getComputedStyle(el);
    var span = function (v) { var m = /span\s+(\d+)/.exec(v || ''); return m ? parseInt(m[1], 10) : 1; };
    var w = span(cs.gridColumnEnd);
    var h = span(cs.gridRowEnd);
    if (w === 1 && el.classList.contains('os-w4x2')) { w = 4; } else if (w === 1 && (el.classList.contains('os-w2x2') || el.classList.contains('os-w2'))) { w = 2; }
    if (h === 1 && (el.classList.contains('os-w4x2') || el.classList.contains('os-w2x2'))) { h = 2; }
    return { w: w, h: h };
  }
  // The person's page a screen belongs to, and which screen of it it is (0 the page itself).
  function ownerOf(page) {
    var k = 0;
    while (page && page.hasAttribute('data-continues') && page.previousElementSibling) { page = page.previousElementSibling; k++; }
    return { page: page, screen: k };
  }
  function screensOf(owner) {
    var list = [owner];
    for (var p = owner.nextElementSibling; p && p.hasAttribute('data-continues'); p = p.nextElementSibling) { list.push(p); }
    return list;
  }
  function allThings(owner) { return screensOf(owner).reduce(function (all, p) { return all.concat(things(p)); }, []); }
  // The things of a person's page for the rules: in the order of the page; a page never arranged at these columns takes the reading order of the arrangement
  // of the nearest other number of columns that has one, so a phone keeps the order the person chose on a large screen.
  function itemsOf(owner, cols) {
    var kept = cellsAll[cols] || {};
    var list = allThings(owner);
    if (asItComes()) { list.sort(function (a, b) { return (order.has(a) ? order.get(a) : 1e6) - (order.has(b) ? order.get(b) : 1e6); }); }
    var arranged = list.some(function (t) { return !!kept[keyOf(t)]; });
    if (!arranged) {
      var other = Object.keys(cellsAll).map(Number).filter(function (n) { return n !== cols && list.some(function (t) { return !!cellsAll[n][keyOf(t)]; }); })
        .sort(function (a, b) { return Math.abs(a - cols) - Math.abs(b - cols); })[0];
      if (other) {
        var ref = cellsAll[other];
        var at = function (t) { var c = ref[keyOf(t)]; return c ? c[1] * 100 + c[0] : 1e6 + list.indexOf(t); };
        list.sort(function (a, b) { return at(a) - at(b); });
      }
    }
    return list.map(function (t) {
      var s = spanOf(t);
      return { key: keyOf(t), w: s.w, h: s.h, widget: t.classList.contains('os-widget'), cell: kept[keyOf(t)] || null, el: t };
    });
  }

  // The cell of a thing on its screen as classes (os-at-N, os-row-N: css/os.css; the pages have no style of their own); null takes them away.
  var cellClass = /^os-(at|row)-\d+$/;
  function setCell(el, c, r) {
    Array.prototype.slice.call(el.classList).forEach(function (n) { if (cellClass.test(n)) { el.classList.remove(n); } });
    if (c !== null && c !== undefined) { el.classList.add('os-at-' + (c + 1), 'os-row-' + (r + 1)); }
  }

  var lastGrid = null;
  function flow() {
    if (!pagesEl) { return; }
    var g = measure();
    if (!g || !Grid) { return; }
    lastGrid = g;
    // the screens of a page come back to it, then each thing goes to the screen of its cell
    var owner = null;
    pages().forEach(function (page) {
      if (page.hasAttribute('data-continues') && owner) {
        things(page).forEach(function (t) { owner.appendChild(t); });
        page.remove();
      } else {
        owner = page;
      }
    });
    pages().forEach(function (page) {
      var items = itemsOf(page, g.cols);
      var at = Grid.place(items, g.cols, g.rows, { fillUp: asItComes() });
      var screens = [page];
      var last = page;
      items.filter(function (i) { return at[i.key]; })
        .sort(function (a, b) { return at[a.key].r - at[b.key].r || at[a.key].c - at[b.key].c; })
        .forEach(function (i) {
          var p = at[i.key];
          var s = Grid.screenOf(p.r, g.rows);
          while (screens.length <= s) {
            var next = document.createElement('div');
            next.className = 'os-grid os-page';
            next.setAttribute('data-page', '');
            next.setAttribute('data-continues', '');
            next.setAttribute('role', 'group');
            pagesEl.insertBefore(next, last.nextElementSibling);
            screens.push(next);
            last = next;
          }
          var r = s === 0 ? p.r : p.r - s * g.rows;
          screens[s].appendChild(i.el);
          setCell(i.el, p.c, r);
          i.el._cell = [p.c, p.r];
        });
    });
    // what is no longer on a page (a folder, off the screen, the dock) has no cell there
    $$('[data-home-key]').forEach(function (t) { if (t._cell && !t.closest('.os-page')) { setCell(t, null); t._cell = null; } });
    labelPages();
    markEmpty();
    renderDots();
  }

  // The person put something on a page: every thing of it keeps its cell from now on (at this number of columns), so nothing moves up into a gap.
  function pin(owner) {
    if (!lastGrid || !owner) { return; }
    var kept = cellsFor(lastGrid.cols);
    allThings(owner).forEach(function (t) { if (t._cell) { kept[keyOf(t)] = t._cell.slice(); } });
  }
  // Something new on a page the person arranged (a free cell it took): it keeps it too. A page that flows goes on flowing.
  function settle(owner) {
    if (!lastGrid || !owner) { return; }
    var kept = cellsAll[lastGrid.cols] || {};
    if (allThings(owner).some(function (t) { return !!kept[keyOf(t)]; })) { pin(owner); }
  }
  // A thing let go at the cell (c, r) of a person's page (r over all its screens): it takes it, what it covers moves aside (js/home-grid.js drop()).
  function dropAt(el, owner, c, r) {
    var g = lastGrid || measure();
    if (!g || !owner) { return; }
    if (allThings(owner).indexOf(el) < 0) { owner.appendChild(el); }
    mine();
    var at = snapshot();
    flow();
    var cells = Grid.drop(itemsOf(owner, g.cols), g.cols, g.rows, keyOf(el), c, r);
    var kept = cellsFor(g.cols);
    Object.keys(cells).forEach(function (k) { kept[k] = cells[k]; });
    flow();
    glide(at);
  }
  // The cell under a point of a page (a screen of it): the nearest, inside the grid.
  function cellAt(page, x, y) {
    var g = lastGrid || measure();
    if (!g || !page) { return null; }
    var box = page.getBoundingClientRect();
    var cs = getComputedStyle(page);
    var left = box.left + (parseFloat(cs.paddingLeft) || 0);
    var top = box.top + (parseFloat(cs.paddingTop) || 0);
    var c = Math.max(0, Math.min(g.cols - 1, Math.round((x - left) / g.colStep)));
    var r = Math.max(0, Math.round((y - top) / g.rowStep));
    if (g.rows !== Infinity) { r = Math.min(g.rows - 1, r); }
    var o = ownerOf(page);
    return { owner: o.page, c: c, r: (g.rows === Infinity ? 0 : o.screen * g.rows) + r };
  }

  // Empty pages go (while editing they stay, so that something can be put there); one page always stays. A page goes with all its screens, only when
  // all of them are empty (the person may have put things low on it, below an empty first screen).
  function pruneEmptyPages() {
    var now = currentPage();
    pages().filter(function (p) { return !p.hasAttribute('data-continues'); }).forEach(function (owner) {
      var screens = screensOf(owner);
      if (screens.every(function (s) { return things(s).length === 0; }) && pages().length > screens.length) { screens.forEach(function (s) { s.remove(); }); }
    });
    flow();
    goToPage(Math.min(now, pages().length - 1), false);
  }

  if (pagesEl) {
    var ticking = false;
    pagesEl.addEventListener('scroll', function () {
      if (ticking) { return; }
      ticking = true;
      requestAnimationFrame(function () { ticking = false; updateDots(); });
    }, { passive: true });
    if (dotsEl) {
      dotsEl.addEventListener('click', function (e) {
        var dot = e.target.closest('.os-dot');
        if (dot) { goToPage(parseInt(dot.getAttribute('data-page-index'), 10), true); }
      });
    }
    // Native dragging of a link or a picture would take the place of moving a thing (on a page, in a folder, in the dock).
    document.addEventListener('dragstart', function (e) { if (e.target.closest && e.target.closest('.os-pages, .os-folder, .os-dock, .os-drawer')) { e.preventDefault(); } });
    keepOrder();
    flow();
    // Another size of the window holds more or less: the pages flow again, and the thing that was first on the screen stays in sight.
    var resizing = null;
    window.addEventListener('resize', function () {
      if (resizing === null) { var shown = pages()[currentPage()]; resizing = { first: shown ? things(shown)[0] : null }; }
      clearTimeout(resizing.timer);
      resizing.timer = setTimeout(function () {
        var first = resizing.first;
        resizing = null;
        if (drag) { return; }
        flow();
        if (first && first.parentNode) { goToPage(pages().indexOf(first.parentNode), false); }
        updateDots();
      }, 150);
    });
    // A reload (the home screen refreshes itself) comes back to the page the person was on.
    try {
      var kept = parseInt(sessionStorage.getItem(PAGE) || '0', 10);
      if (kept > 0 && kept < pages().length) { goToPage(kept, false); }
    } catch (e) { /* private mode */ }
    updateDots();
  }

  // ------------------------------------------------------------------ keeping the arrangement (the account has it)

  var saveTimer = null;
  function layout() {
    var sizes = {};
    $$('[data-home-key][data-size]').forEach(function (el) {
      if (el.closest('.os-ghost')) { return; }
      var size = el.getAttribute('data-size');
      if (size && size !== el.getAttribute('data-size-default')) { sizes[keyOf(el)] = size; }
    });
    return {
      // the person's pages: what continued on the next screen belongs to the page before it; none while the home screen is as it comes (only the dock
      // or the editing changed), so that it stays so
      pages: asItComes() ? [] : pages().reduce(function (all, p) {
        var keys = things(p).map(keyOf);
        if (p.hasAttribute('data-continues') && all.length) { all[all.length - 1] = all[all.length - 1].concat(keys); } else { all.push(keys); }
        return all;
      }, []).filter(function (keys) { return keys.length > 0; }),
      hidden: hiddenBox ? things(hiddenBox).map(keyOf) : [],
      sizes: sizes,
      // the dock as the person keeps it, or null: as it comes
      dock: dock && dock.hasAttribute('data-dock-custom') ? dockKeys() : null,
      folders: folderPanels().map(function (panel) {
        return { key: panel.getAttribute('data-folder-key'), name: folderName(panel), items: things(gridOf(panel)).map(keyOf) };
      }),
      // where the person put things, per number of columns (only what is on a page now)
      cells: (function () {
        var on = {};
        pages().forEach(function (p) { things(p).forEach(function (t) { on[keyOf(t)] = true; }); });
        var out = {};
        Object.keys(cellsAll).forEach(function (cols) {
          var kept = {};
          Object.keys(cellsAll[cols]).forEach(function (k) { if (on[k]) { kept[k] = cellsAll[cols][k]; } });
          if (Object.keys(kept).length) { out[cols] = kept; }
        });
        return out;
      })(),
    };
  }
  function token() {
    var t = $('input[name="__RequestVerificationToken"]');
    return t ? t.value : '';
  }
  function failed() {
    if (window.MatUi && window.MatUi.toast) { window.MatUi.toast('The home screen could not be saved. Try again in a moment.', { tone: 'danger' }); }
  }
  var inflight = Promise.resolve();
  function send(keepalive) {
    saveTimer = null;
    inflight = fetch('/api/home', {
      method: 'PUT',
      credentials: 'same-origin',
      keepalive: !!keepalive,
      headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token() },
      body: JSON.stringify(layout()),
    }).then(function (r) { if (!r.ok) { failed(); } }, function () { if (!keepalive) { failed(); } });
  }
  function save() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(function () { send(false); }, 400);
  }
  window.addEventListener('pagehide', function () { if (saveTimer) { clearTimeout(saveTimer); send(true); } });

  function resetLayout() {
    var ask = window.MatUi && window.MatUi.confirm
      ? window.MatUi.confirm('The pages, the places of the apps and widgets, their sizes, your folders, the dock and what you took off the screen are forgotten, and the home screen is as it comes.', { title: 'Reset the home screen?', ok: 'Reset', danger: true })
      : Promise.resolve(window.confirm('Reset the home screen?'));
    ask.then(function (yes) {
      if (!yes) { return; }
      clearTimeout(saveTimer);
      saveTimer = null;
      // After a save that is still on its way, so that it cannot bring the old arrangement back.
      inflight.then(function () { return fetch('/api/home', { method: 'DELETE', credentials: 'same-origin', headers: { 'RequestVerificationToken': token() } }); })
        .then(function (r) {
          if (!r.ok) { failed(); return; }
          try { sessionStorage.removeItem(PAGE); } catch (e) { /* private mode */ }
          location.reload();
        }, failed);
    });
  }

  // ------------------------------------------------------------------ moving things: animated, to a place, to a page, off the screen

  // FLIP: where everything was, then let each glide from there to its new place.
  function snapshot(list) {
    var at = [];
    if (list) { list.forEach(function (el) { at.push({ el: el, r: el.getBoundingClientRect() }); }); return at; }
    pages().forEach(function (page) { things(page).forEach(function (el) { at.push({ el: el, r: el.getBoundingClientRect() }); }); });
    return at;
  }
  function glide(at) {
    if (reduced) { return; }
    at.forEach(function (a) {
      if (drag && a.el === drag.el) { return; }
      var r = a.el.getBoundingClientRect();
      var dx = a.r.left - r.left;
      var dy = a.r.top - r.top;
      // Only what moved on the page that is seen; a thing that changed pages jumps.
      if ((dx || dy) && Math.abs(dx) < window.innerWidth && a.el.animate) {
        a.el.animate([{ transform: 'translate(' + dx + 'px, ' + dy + 'px)' }, { transform: 'none' }], { duration: 220, easing: 'cubic-bezier(.2, .9, .25, 1)' });
      }
    });
  }
  // To another page (or into one from a folder, off the screen, the drawer): it takes the first free cell there; on the same page it keeps its cell.
  function moveTo(el, page, before) {
    if (before === el || (el.parentNode === page && el.nextSibling === before)) { return; }
    var from = el.closest('.os-page');
    var to = ownerOf(page).page;
    if (!from || ownerOf(from).page !== to) { forget(keyOf(el)); }
    mine();
    var at = snapshot();
    page.insertBefore(el, before || null);
    flow();
    glide(at);
  }
  function moveToPage(el, index) {
    var page = index >= pages().length ? createPage() : pages()[index];
    moveTo(el, page, null);
    pin(ownerOf(el.parentNode).page);
    goToPage(pages().indexOf(el.parentNode), true);
    if (!editing) { setTimeout(pruneEmptyPages, 450); }
    save();
  }
  // One place back or on (its menu): the cell of the thing before or after it in reading order, which moves aside.
  function moveBy(el, step) {
    var owner = ownerOf(el.parentNode).page;
    var list = allThings(owner).filter(function (t) { return t._cell; }).sort(function (a, b) { return a._cell[1] - b._cell[1] || a._cell[0] - b._cell[0]; });
    var other = list[list.indexOf(el) + step];
    if (!other) { return; }
    dropAt(el, owner, other._cell[0], other._cell[1]);
    save();
    try { el.focus(); } catch (e) { /* not focusable */ }
  }
  // A step across or down (the arrow keys while editing): to the next cell, what is there moves aside.
  function nudge(el, dc, dr) {
    if (!el._cell) { return; }
    var owner = ownerOf(el.parentNode).page;
    var c = el._cell[0] + dc;
    var r = el._cell[1] + dr;
    if (c < 0 || r < 0 || (lastGrid && c + spanOf(el).w > lastGrid.cols)) { return; }
    dropAt(el, owner, c, r);
    goToPage(pages().indexOf(el.parentNode), true);
    save();
    try { el.focus({ preventScroll: true }); } catch (e) { /* not focusable */ }
  }

  var sizeClass = { small: 'os-w2', medium: 'os-w2x2', wide: 'os-w4x2' };
  // Another size: a widget keeps its cell where it can, and what it now covers moves aside.
  function setSize(el, size) {
    mine();
    var at = snapshot();
    var page = el.closest('.os-page');
    var cell = el._cell ? el._cell.slice() : null;
    applySize(el, size);
    labelResize(el);
    if (page && cell) {
      var owner = ownerOf(page).page;
      var cells = Grid.drop(itemsOf(owner, lastGrid.cols), lastGrid.cols, lastGrid.rows, keyOf(el), cell[0], cell[1]);
      var kept = cellsFor(lastGrid.cols);
      Object.keys(cells).forEach(function (k) { kept[k] = cells[k]; });
    }
    flow();
    glide(at);
    save();
  }

  // MatOS itself (the planet, data-os-fixed: Support/Launcher.MatOSKey) cannot leave the home screen: never off it, never out of the dock, never into a folder.
  function fixed(el) { return !!el && !!el.hasAttribute && el.hasAttribute('data-os-fixed'); }
  // Off the screen: a gap stays where it was (the others keep their cells); back on the screen it takes the first free cell.
  function hide(el) {
    if (!hiddenBox || fixed(el)) { return; }
    mine();
    var at = snapshot();
    var page = el.closest('.os-page');
    if (page) { pin(ownerOf(page).page); }
    forget(keyOf(el));
    $$(':scope > .os-remove, :scope > .os-resize', el).forEach(function (b) { b.remove(); });
    var panel = el.closest('[data-folder-key]');
    hiddenBox.appendChild(el);
    if (panel) { paintFolder(panel); }
    flow();
    glide(at);
    updateEditbar();
    save();
  }
  function restore(el) {
    var page = pages()[currentPage()] || pages()[0];
    if (!page) { return; }
    mine();
    var at = snapshot();
    forget(keyOf(el));
    page.appendChild(el);
    if (editing) { editHandles(el); }
    flow();
    // on an arranged page it keeps the free cell it took
    settle(ownerOf(el.parentNode).page);
    glide(at);
    if (!reduced && el.animate) { el.animate([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 260, easing: 'cubic-bezier(.2, .9, .25, 1)' }); }
    markEmpty();
    updateEditbar();
    save();
  }

  // ------------------------------------------------------------------ the dock: the apps the person keeps there (and the windows, above)

  // The apps it can have are all drawn: those kept in the dock (data-os-dock), the others out of sight (data-os-dockable), so that keeping one, taking one
  // out and Reset the Dock need no reload. The account keeps the keys in order (layout().dock), or nothing while it is as it comes (data-dock-default).
  var dockThing = '.os-dock__kept > [data-dock-key]';
  var dockSlot = null;
  function dockKeys() { return dockKept ? $$(':scope > [data-dock-key]', dockKept).map(function (el) { return el.getAttribute('data-dock-key'); }) : []; }
  function dockEntry(key, root) {
    var list = root ? [root] : [dockKept, dockSpare];
    for (var i = 0; i < list.length; i++) {
      var hit = list[i] ? $$(':scope > [data-dock-key]', list[i]).filter(function (el) { return el.getAttribute('data-dock-key') === key; })[0] : null;
      if (hit) { return hit; }
    }
    return null;
  }
  function inDock(key) { return !!dockEntry(key, dockKept); }
  // A thing of the screen that can be kept in the dock (an app, a launcher, a part of MatOS): its key, else null.
  function dockableKey(el) { var key = el && keyOf(el); return key && dockEntry(key) ? key : null; }
  function markDock() {
    if (!dock) { return; }
    dock.classList.toggle('is-empty', dockKeys().length === 0 && !(dockSlot && dockSlot.parentNode));
  }
  function dockSnapshot() { return dockKept ? $$(':scope > *', dockKept).map(function (el) { return { el: el, r: el.getBoundingClientRect() }; }) : []; }
  function dockChanged(custom) {
    if (custom !== false) { dock.setAttribute('data-dock-custom', ''); }
    markDock();
    reconcileEntries();
    markRunning(active());
    save();
  }
  function popIn(el) {
    if (!reduced && el.animate) { el.animate([{ transform: 'scale(.3)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 240, easing: 'cubic-bezier(.2, .9, .25, 1)' }); }
  }
  // Keep an app in the dock: at the end, or before what is given (the place a drag chose).
  function keepInDock(key, before) {
    var el = dockEntry(key);
    if (!el || !dockKept) { return; }
    var at = dockSnapshot();
    var was = el.parentNode === dockKept;
    dockKept.insertBefore(el, before && before.parentNode === dockKept ? before : null);
    if (editing) { addRemove(el, true); }
    glide(at);
    if (!was) { popIn(el); }
    dockChanged();
  }
  function removeFromDock(el) {
    if (!el || !dockSpare || fixed(el)) { return; }
    var at = dockSnapshot();
    $$(':scope > .os-remove', el).forEach(function (b) { b.remove(); });
    el.classList.remove('is-placeholder');
    dockSpare.appendChild(el);
    glide(at);
    dockChanged();
  }
  function resetDock() {
    if (!dockKept || !dockSpare) { return; }
    var at = dockSnapshot();
    $$(':scope > [data-dock-key]', dockKept).forEach(function (el) { $$(':scope > .os-remove', el).forEach(function (b) { b.remove(); }); dockSpare.appendChild(el); });
    (dock.getAttribute('data-dock-default') || '').split(' ').filter(Boolean).forEach(function (key) {
      var el = dockEntry(key, dockSpare);
      if (el) { dockKept.appendChild(el); if (editing) { addRemove(el, true); } }
    });
    dock.removeAttribute('data-dock-custom');
    glide(at);
    dockChanged(false);
  }
  // Where in the dock a pointer at x would put an app: before the first icon whose middle is right of it (the one dragged and the slot do not count).
  function dockBefore(x, except) {
    var list = $$(':scope > [data-dock-key]', dockKept).filter(function (n) { return n !== except; });
    for (var i = 0; i < list.length; i++) {
      var r = list[i].getBoundingClientRect();
      if (x < r.left + r.width / 2) { return list[i]; }
    }
    return null;
  }
  // An app of the screen dragged over the dock: a gap opens where it would be kept.
  function showDockSlot(x) {
    if (!dockSlot) {
      dockSlot = document.createElement('span');
      dockSlot.className = 'os-dock__slot';
      dockSlot.setAttribute('aria-hidden', 'true');
    }
    var before = dockBefore(x, dockSlot);
    if (dockSlot.parentNode === dockKept && dockSlot.nextElementSibling === before) { return; }
    var at = dockSnapshot();
    dockKept.insertBefore(dockSlot, before);
    dock.classList.add('is-target');
    markDock();
    glide(at);
  }
  function hideDockSlot() {
    if (!dockSlot || !dockSlot.parentNode) { return; }
    var at = dockSnapshot();
    dockSlot.remove();
    dock.classList.remove('is-target');
    markDock();
    glide(at);
  }
  // An icon of the dock dragged along it takes its place; far enough above it, letting go takes it out of the dock.
  function dockHover(x, y) {
    var box = dock.getBoundingClientRect();
    drag.away = y < box.top - 40;
    drag.ghost.classList.toggle('is-leaving-dock', drag.away);
    if (drag.away) { return; }
    var before = dockBefore(x, drag.el);
    if (drag.el.nextElementSibling === before) { return; }
    var at = dockSnapshot();
    dockKept.insertBefore(drag.el, before);
    glide(at);
  }

  // ------------------------------------------------------------------ the person's folders (an app dragged onto another makes one, like a phone)

  // A folder is a thing of a page (its tile, data-os-folder) and a panel (data-folder-key, in data-os-folders) whose grid holds the apps in it as things
  // (data-home-key), so they keep their menu and can be dragged in it and out of it. The tile shows the small icons of the first nine (paintFolder).
  var foldersBox = $('[data-os-folders]');
  var folderThing = '.os-folder__grid > [data-home-key]';
  function isAppKey(key) { return /^[as]:/.test(key || ''); }
  function folderPanels() { return foldersBox ? $$(':scope > [data-folder-key]', foldersBox) : []; }
  function gridOf(panel) { return $('[data-folder-grid]', panel); }
  function folderName(panel) { var t = $('[data-folder-title]', panel); return t ? t.textContent.trim() : 'Folder'; }
  function panelOf(btn) { var p = btn ? document.getElementById(btn.getAttribute('data-os-folder') || '') : null; return p && p.hasAttribute('data-folder-key') ? p : null; }
  function tileOf(panel) { return $('[data-os-folder="' + panel.id + '"]'); }
  function isUserFolder(el) { return !!el && el.classList.contains('os-folderbtn') && !!panelOf(el); }
  // The name of a folder as the account keeps it (HomeLayout.FolderName): trimmed, 1 to 40 characters, no control character.
  function cleanName(text) {
    var name = (text || '').replace(/\s+/g, ' ').trim();
    return name && name.length <= 40 && !/[\u0000-\u001F\u007F]/.test(name) ? name : null;
  }

  function paintFolder(panel) {
    var tile = tileOf(panel);
    if (!tile) { return; }
    var box = $('.os-folderbtn__icon', tile);
    var items = things(gridOf(panel));
    box.innerHTML = '';
    items.slice(0, 9).forEach(function (el) {
      var pic = $('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico', el);
      if (pic) { box.appendChild(pic.cloneNode(true)); }
    });
    var name = folderName(panel);
    var label = $('[data-folder-label]', tile);
    if (label) { label.textContent = name; }
    tile.setAttribute('data-home-name', name);
    tile.setAttribute('title', name);
    tile.setAttribute('data-name', [name].concat(items.map(nameOf)).join(' ').toLowerCase());
    tile.setAttribute('aria-label', name + ', folder, ' + items.length + (items.length === 1 ? ' app' : ' apps'));
  }
  function paintFolders() { folderPanels().forEach(paintFolder); }

  function newKey() {
    var key;
    do { key = 'f:' + Math.random().toString(36).slice(2, 8); } while (key.length < 5 || $('[data-home-key="' + key + '"], [data-folder-key="' + key + '"]'));
    return key;
  }
  // A new folder: its tile before the given thing, its panel with the apps in it (the first is the one it was dropped on), open to be named.
  function makeFolder(anchor, apps) {
    if (!foldersBox) { return null; }
    mine();
    var key = newKey();
    var id = 'os-folder-u-' + key.slice(2);
    var tile = document.createElement('button');
    tile.type = 'button';
    tile.className = 'os-app os-folderbtn';
    tile.setAttribute('data-os-folder', id);
    tile.setAttribute('aria-haspopup', 'dialog');
    tile.setAttribute('aria-expanded', 'false');
    tile.setAttribute('data-home-key', key);
    tile.innerHTML = '<span class="os-app__icon os-folderbtn__icon" aria-hidden="true"></span><span class="os-app__label" data-folder-label></span>';
    var panel = document.createElement('div');
    panel.className = 'os-folder';
    panel.id = id;
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-labelledby', id + '-title');
    panel.setAttribute('data-folder-key', key);
    panel.hidden = true;
    panel.innerHTML = '<div class="os-folder__panel"><h2 class="os-folder__title"><span data-folder-title></span></h2><div class="os-folder__grid" data-folder-grid></div>' +
      '<p class="os-folder__empty">This folder is empty. Drag apps onto it, or delete it in its menu.</p></div>';
    $('.os-folder__title', panel).id = id + '-title';
    $('[data-folder-title]', panel).textContent = 'Folder';
    foldersBox.appendChild(panel);
    var at = snapshot();
    // the folder takes the cell of the app it was made on; the cell the other came from stays a gap
    var home = anchor.closest('.os-page');
    var anchorCell = anchor._cell ? anchor._cell.slice() : null;
    if (home && lastGrid) { pin(ownerOf(home).page); }
    anchor.parentNode.insertBefore(tile, anchor);
    if (home && lastGrid && anchorCell) { cellsFor(lastGrid.cols)[keyOf(tile)] = anchorCell; }
    apps.forEach(function (el) { forget(keyOf(el)); gridOf(panel).appendChild(el); if (editing) { addRemove(el); } });
    if (editing) { addRemove(tile); }
    paintFolder(panel);
    flow();
    glide(at);
    popIn(tile);
    save();
    return tile;
  }
  // An app into a folder (at its end): dropped on its tile, or from the menu.
  function intoFolder(el, panel) {
    mine();
    var at = snapshot();
    var page = el.closest('.os-page');
    if (page && lastGrid) { pin(ownerOf(page).page); }
    forget(keyOf(el));
    gridOf(panel).appendChild(el);
    if (editing) { addRemove(el); }
    paintFolder(panel);
    flow();
    glide(at);
    markEmpty();
    save();
  }
  // An app out of its folder: on the page of the folder, right after it (or at the end of the page that is seen).
  function outOfFolder(el) {
    var panel = el.closest('[data-folder-key]');
    var tile = panel ? tileOf(panel) : null;
    var page = tile && tile.closest('.os-page') ? tile.parentNode : pages()[currentPage()] || pages()[0];
    moveTo(el, page, tile && tile.parentNode === page ? tile.nextSibling : null);
    if (panel) { paintFolder(panel); }
    save();
  }
  // Delete a folder: the apps in it go on the page where it was, in their order.
  function deleteFolder(tile) {
    var panel = panelOf(tile);
    if (!panel) { return; }
    mine();
    var at = snapshot();
    var page = tile.closest('.os-page') || pages()[currentPage()] || pages()[0];
    var next = tile.parentNode === page ? tile.nextSibling : null;
    things(gridOf(panel)).forEach(function (el) { forget(keyOf(el)); page.insertBefore(el, next); });
    forget(keyOf(tile));
    tile.remove();
    panel.remove();
    flow();
    settle(ownerOf(page).page);
    glide(at);
    markEmpty();
    updateEditbar();
    save();
  }

  function openFolder(btn, rename) {
    var folder = document.getElementById(btn.getAttribute('data-os-folder'));
    if (!folder) { return; }
    closeMenus();
    closeFolders();
    folder.hidden = false;
    btn.setAttribute('aria-expanded', 'true');
    if (rename && folder.hasAttribute('data-folder-key')) { startRename(folder); return; }
    var first = $('.os-app', folder);
    if (first) { first.focus(); } else { var head = $('.os-folder__title', folder); if (head) { head.setAttribute('tabindex', '-1'); head.focus(); } }
  }
  // Renaming: the title of an open folder becomes a field (a click on it, Rename in the menu of its tile); Enter or leaving it keeps the name, Escape not.
  function startRename(panel) {
    var title = $('[data-folder-title]', panel);
    if (!title || $('.os-folder__name', panel)) { return; }
    var input = document.createElement('input');
    input.type = 'text';
    input.className = 'os-folder__name';
    input.maxLength = 40;
    input.value = title.textContent;
    input.setAttribute('aria-label', 'Name of the folder');
    input.setAttribute('autocomplete', 'off');
    title.hidden = true;
    title.parentNode.appendChild(input);
    var done = false;
    var finish = function (keep) {
      if (done) { return; }
      done = true;
      var name = keep ? cleanName(input.value) : null;
      if (name && name !== title.textContent) { title.textContent = name; paintFolder(panel); save(); }
      input.remove();
      title.hidden = false;
    };
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Enter') { e.preventDefault(); finish(true); var first = $('.os-app', panel); if (first) { first.focus(); } }
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); finish(false); }
    });
    input.addEventListener('blur', function () { finish(true); });
    input.finish = finish;
    input.focus();
    input.select();
  }
  function endRenames() { $$('.os-folder__name').forEach(function (input) { if (input.finish) { input.finish(true); } }); }

  // ------------------------------------------------------------------ the widget gallery (Add a widget), like the one of a phone

  // Every widget there is, grouped (MatOS, then each app: IndexModel.Gallery). A widget is a thing of a page or waits off the screen (hiddenBox): removing one
  // puts it back here. A preview is the widget itself, cloned from the page in the size chosen; Add (or a click on the preview) puts it at the end of the page
  // that is seen, a drag of the preview onto the page puts it where it is let go.
  var gallery = $('[data-os-gallery]');
  var galleryFrom = null;
  var galleryDrag = null;
  function isWidget(el) { return !!el && el.hasAttribute('data-widget'); }
  function widgetOf(key) {
    var roots = pages().concat(hiddenBox ? [hiddenBox] : []);
    for (var i = 0; i < roots.length; i++) {
      var hit = things(roots[i]).filter(function (el) { return keyOf(el) === key; })[0];
      if (hit) { return hit; }
    }
    return null;
  }
  function sizesOf(el) { return (el.getAttribute('data-sizes') || '').split(' ').filter(Boolean); }
  function applySize(el, size) {
    Object.keys(sizeClass).forEach(function (s) { el.classList.remove(sizeClass[s]); });
    el.classList.add(sizeClass[size] || 'os-w2');
    el.setAttribute('data-size', size);
  }
  function paintGalleryItem(item) {
    var el = widgetOf(item.getAttribute('data-gallery-key'));
    var sizes = (item.getAttribute('data-sizes') || '').split(' ').filter(Boolean);
    var size = item.getAttribute('data-choice') || (el && el.getAttribute('data-size')) || item.getAttribute('data-size-default') || sizes[0] || 'small';
    if (sizes.length && sizes.indexOf(size) === -1) { size = sizes[0]; }
    item.setAttribute('data-choice', size);
    var on = !!el && !(hiddenBox && hiddenBox.contains(el));
    item.classList.toggle('is-on', on);
    item.hidden = !el;
    $$('[data-gallery-size]', item).forEach(function (b) { b.setAttribute('aria-checked', b.getAttribute('data-gallery-size') === size ? 'true' : 'false'); });
    var box = $('[data-gallery-preview]', item);
    box.innerHTML = '';
    box.setAttribute('data-size', size);
    if (!el) { return; }
    var copy = el.cloneNode(true);
    $$('.os-remove, .os-resize, [id]', copy).forEach(function (n) { if (n.id) { n.removeAttribute('id'); } else { n.remove(); } });
    ['data-home-key', 'data-window', 'href', 'id', 'data-widget'].forEach(function (a) { copy.removeAttribute(a); });
    copy.classList.remove('is-placeholder');
    applySize(copy, size);
    copy.removeAttribute('data-sizes');
    box.appendChild(copy);
    copy.inert = true;
    box.parentNode.setAttribute('data-addable', on ? 'false' : 'true');
  }
  function openGallery() {
    if (!gallery || !pagesEl) { return; }
    closeDrawer('quick');
    galleryFrom = document.activeElement;
    closeMenus();
    closeFolders();
    $$('[data-gallery-key]', gallery).forEach(function (item) { item.removeAttribute('data-choice'); paintGalleryItem(item); });
    gallery.hidden = false;
    var first = $('.os-gallery__item:not(.is-on):not([hidden]) [data-gallery-add]', gallery) || $('[data-os-gallery-close]', gallery);
    if (first) { first.focus(); }
  }
  function closeGallery() {
    if (!gallery || gallery.hidden) { return; }
    gallery.hidden = true;
    if (galleryFrom && body.contains(galleryFrom)) { try { galleryFrom.focus({ preventScroll: true }); } catch (e) { /* no focus */ } }
  }
  // A widget from the gallery to the end of the page that is seen, in the size chosen.
  function addWidget(item) {
    var el = widgetOf(item.getAttribute('data-gallery-key'));
    if (!el || !hiddenBox || !hiddenBox.contains(el)) { return; }
    applySize(el, item.getAttribute('data-choice') || el.getAttribute('data-size') || 'small');
    closeGallery();
    restore(el);
    goToPage(pages().indexOf(el.parentNode), true);
    try { el.focus({ preventScroll: true }); } catch (e) { /* not focusable */ }
  }
  if (gallery) {
    gallery.addEventListener('click', function (e) {
      var t = e.target;
      if (t.closest('[data-os-gallery-close]') || !t.closest('.os-gallery__panel')) { closeGallery(); return; }
      var item = t.closest('[data-gallery-key]');
      if (!item) { return; }
      var size = t.closest('[data-gallery-size]');
      if (size) { item.setAttribute('data-choice', size.getAttribute('data-gallery-size')); paintGalleryItem(item); return; }
      if (item.classList.contains('is-on')) { return; }
      if (t.closest('[data-gallery-add]') || t.closest('[data-gallery-preview]')) { if (suppressClick) { suppressClick = false; return; } addWidget(item); }
    });
    // A preview dragged out of the gallery: the gallery closes and the widget is on the page, under the pointer, as any thing that is dragged.
    gallery.addEventListener('pointerdown', function (e) {
      var preview = e.target.closest('[data-gallery-preview]');
      var item = preview && preview.closest('[data-gallery-key]');
      if (!item || item.classList.contains('is-on') || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
      galleryDrag = { item: item, id: e.pointerId, x0: e.clientX, y0: e.clientY };
    });
  }
  document.addEventListener('pointermove', function (e) {
    if (!galleryDrag || e.pointerId !== galleryDrag.id || drag) { return; }
    if (Math.abs(e.clientX - galleryDrag.x0) + Math.abs(e.clientY - galleryDrag.y0) < 8) { return; }
    var item = galleryDrag.item;
    galleryDrag = null;
    var el = widgetOf(item.getAttribute('data-gallery-key'));
    var page = pages()[currentPage()] || pages()[0];
    if (!el || !page) { return; }
    e.preventDefault();
    applySize(el, item.getAttribute('data-choice') || 'small');
    closeGallery();
    mine();
    page.appendChild(el);
    if (editing) { editHandles(el); }
    flow();
    drag = { el: el, id: e.pointerId, x0: e.clientX, y0: e.clientY, started: false, where: 'page' };
    startDrag(e);
    var r = el.getBoundingClientRect();
    drag.dx = Math.min(r.width / 2, 120);
    drag.dy = 24;
    // let go nowhere (Escape): back into the gallery
    drag.origin = { parent: hiddenBox, next: null };
    moveDrag(e.clientX, e.clientY);
  }, { passive: false });
  document.addEventListener('pointerup', function (e) { if (galleryDrag && e.pointerId === galleryDrag.id) { galleryDrag = null; } });

  // ------------------------------------------------------------------ the size of a widget in place (its handle while editing)

  // A corner handle on every widget that offers more than one size: dragged, the widget takes the size nearest to where the pointer is (two columns or four,
  // one row or two); a click or Enter takes the next size. The menu of the widget has its sizes too.
  var sizing = null;
  function addResize(el) {
    var sizes = sizesOf(el);
    if (sizes.length < 2 || $(':scope > .os-resize', el)) { return; }
    var b = document.createElement('button');
    b.type = 'button';
    b.className = 'os-resize';
    b.title = 'Drag or click to change the size';
    el.appendChild(b);
    labelResize(el);
  }
  function labelResize(el) {
    var b = $(':scope > .os-resize', el);
    if (b) { b.setAttribute('aria-label', 'Size of ' + nameOf(el) + ': ' + (el.getAttribute('data-size') || 'small') + '. Change it'); }
  }
  function editHandles(el) {
    addRemove(el);
    if (isWidget(el)) { addResize(el); }
  }
  function nextSize(el) {
    var sizes = sizesOf(el);
    var i = sizes.indexOf(el.getAttribute('data-size'));
    setSize(el, sizes[(i + 1) % sizes.length]);
    labelResize(el);
  }
  // The size nearest to a box of w by h on the grid of the page, among those the widget offers.
  function sizeFor(el, w, h) {
    var page = el.parentNode;
    var cs = getComputedStyle(page);
    var cols = cs.gridTemplateColumns.split(' ').length;
    var gapX = parseFloat(cs.columnGap) || 0;
    var col = (page.getBoundingClientRect().width - gapX * (cols - 1)) / cols + gapX;
    var row = (parseFloat(cs.gridAutoRows) || 118) + (parseFloat(cs.rowGap) || 0);
    var want = w > col * 3 ? 'wide' : h > row * 1.5 ? 'medium' : 'small';
    var order = { small: ['small', 'medium', 'wide'], medium: ['medium', 'small', 'wide'], wide: ['wide', 'medium', 'small'] }[want];
    var sizes = sizesOf(el);
    return order.filter(function (s) { return sizes.indexOf(s) !== -1; })[0] || sizes[0];
  }
  document.addEventListener('pointerdown', function (e) {
    var grip = e.target.closest ? e.target.closest('.os-resize') : null;
    if (!grip || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
    var el = grip.parentNode;
    if (!el.parentNode || !el.parentNode.classList || !el.parentNode.classList.contains('os-page')) { return; }
    e.preventDefault();
    var r = el.getBoundingClientRect();
    sizing = { el: el, id: e.pointerId, x0: e.clientX, y0: e.clientY, left: r.left, top: r.top, moved: false };
    body.classList.add('os-sizing');
  });
  document.addEventListener('pointermove', function (e) {
    if (!sizing || e.pointerId !== sizing.id) { return; }
    if (!sizing.moved && Math.abs(e.clientX - sizing.x0) + Math.abs(e.clientY - sizing.y0) < 5) { return; }
    sizing.moved = true;
    e.preventDefault();
    var size = sizeFor(sizing.el, e.clientX - sizing.left, e.clientY - sizing.top);
    if (size && size !== sizing.el.getAttribute('data-size')) { setSize(sizing.el, size); labelResize(sizing.el); }
  }, { passive: false });
  function endResize(e) {
    if (!sizing || e.pointerId !== sizing.id) { return; }
    // the click that ends a drag of the handle (often beside the widget) neither ends editing nor takes another size
    if (sizing.moved) { suppressClick = true; }
    sizing = null;
    body.classList.remove('os-sizing');
  }
  document.addEventListener('pointerup', endResize);
  document.addEventListener('pointercancel', endResize);

  // ------------------------------------------------------------------ editing the home screen (wiggle, minus, Show again, Done)

  // The minus of a thing while editing: off the home screen, or (an icon of the dock) out of the dock.
  function addRemove(el, ofDock) {
    if (fixed(el) || $(':scope > .os-remove', el)) { return; }
    var b = document.createElement('button');
    b.type = 'button';
    b.className = 'os-remove';
    b.setAttribute('aria-label', 'Remove ' + nameOf(el) + (ofDock ? ' from the Dock' : ' from the home screen'));
    b.title = ofDock ? 'Remove from the Dock' : 'Remove from the home screen';
    b.innerHTML = icon('minus');
    el.appendChild(b);
  }
  function updateEditbar() {
    var show = editbar && $('[data-os-showhidden]', editbar);
    // a widget waits in the gallery (Add a widget), the rest here
    if (show) { show.hidden = !hiddenBox || things(hiddenBox).filter(function (el) { return !isWidget(el); }).length === 0; }
  }
  function hold() { body.classList.toggle('os-hold', editing || !!(drag && drag.started)); }
  function setEditing(on) {
    if (!pagesEl || editing === on) { return; }
    editing = on;
    body.classList.toggle('os-editing', on);
    if (editbar) { editbar.hidden = !on; }
    closeMenus();
    if (on) {
      pages().forEach(function (page) { things(page).forEach(function (el) { editHandles(el); }); });
      $$(folderThing).forEach(function (el) { addRemove(el); });
      $$(dockThing).forEach(function (el) { addRemove(el, true); });
      updateEditbar();
      var done = editbar && $('[data-os-done]', editbar);
      if (done) { done.focus(); }
    } else {
      $$('.os-remove, .os-resize').forEach(function (b) { b.remove(); });
      pruneEmptyPages();
      save();
    }
    hold();
  }
  if (editbar) {
    editbar.addEventListener('click', function (e) {
      var b = e.target.closest('button');
      if (!b) { return; }
      // The bar's own click: it must not reach the document, which closes a menu the click did not land in (the one "Show again" just opened).
      e.stopPropagation();
      if (b.hasAttribute('data-os-done')) { setEditing(false); }
      if (b.hasAttribute('data-os-addpage')) { createPage(); goToPage(pages().length - 1, true); }
      if (b.hasAttribute('data-os-showhidden')) { var r = b.getBoundingClientRect(); openHiddenMenu(r.left, r.bottom + 6); }
      if (b.hasAttribute('data-os-gallery-open')) { openGallery(); }
    });
  }

  // ------------------------------------------------------------------ dragging a thing (the mouse at once; a finger while editing)

  // Three places a drag can start: a page (thing), an open folder (folderThing) and the dock (dockThing). An app of a page or a folder dropped on the
  // dock is kept there (and stays where it was); dropped on another app it makes a folder with it, on a folder it goes in. An app dragged out of its
  // open folder leaves it for the page. An icon of the dock is moved along it, or dragged away above it to take it out.
  function startDrag(e) {
    var el = drag.el;
    var r = el.getBoundingClientRect();
    drag.started = true;
    drag.dx = e.clientX - r.left;
    drag.dy = e.clientY - r.top;
    drag.origin = { parent: el.parentNode, next: el.nextSibling };
    drag.panel = el.closest('[data-folder-key]');
    drag.dockBefore = drag.where === 'dock' ? dockKeys().join(' ') : null;
    drag.wasDefault = asItComes();
    // the cells as they were: Escape puts everything back (the things moved aside on the way too)
    drag.cellsBefore = JSON.stringify(cellsAll);
    var ghost = el.cloneNode(true);
    ghost.classList.add('os-ghost');
    ghost.removeAttribute('data-home-key');
    ghost.removeAttribute('data-dock-key');
    ghost.removeAttribute('data-tip');
    ghost.setAttribute('aria-hidden', 'true');
    $$('.os-remove, .os-resize, [id]', ghost).forEach(function (n) { if (n.classList.contains('os-remove') || n.classList.contains('os-resize')) { n.remove(); } else { n.removeAttribute('id'); } });
    ghost.style.width = r.width + 'px';
    ghost.style.height = r.height + 'px';
    ghost.style.left = r.left + 'px';
    ghost.style.top = r.top + 'px';
    body.appendChild(ghost);
    drag.ghost = ghost;
    el.classList.add('is-placeholder');
    body.classList.add('os-dragging');
    cancelPress();
    closeMenus();
    hold();
  }

  function clearTurn() {
    if (drag && drag.turn) { clearTimeout(drag.turn.timer); drag.turn = null; }
    $$('.os-dot.is-target').forEach(function (d) { d.classList.remove('is-target'); });
  }
  // Waiting at the edge of the screen (or over a dot) turns the page; the thing comes along to its end. Past the last page a new one begins,
  // unless the last one holds nothing but the thing itself.
  function turnTo(index, why) {
    if (drag.turn && drag.turn.why === why) { return; }
    clearTurn();
    cancelPending();
    drag.cell = null;
    drag.turn = {
      why: why,
      timer: setTimeout(function () {
        if (!drag) { return; }
        var p = pages();
        if (index < 0) { drag.turn = null; return; }
        if (index >= p.length) {
          var last = p[p.length - 1];
          if (things(last).filter(function (t) { return t !== drag.el; }).length === 0) { drag.turn = null; return; }
          createPage();
        }
        moveTo(drag.el, pages()[index], null);
        // A full page let it continue on the next one: the page that has it.
        goToPage(pages().indexOf(drag.el.parentNode), true);
        drag.turn = null;
      }, why.indexOf('dot') === 0 ? 420 : 650),
    };
  }

  // Over the middle of the icon of another app (or of a folder of the person): letting go there makes a folder with it (puts it into the folder), so the
  // things make no room for it meanwhile. Only an app goes into a folder, never a widget or a folder.
  function ontoTarget(target, x, y) {
    if (!target || target === drag.el || !isAppKey(keyOf(drag.el)) || fixed(drag.el) || fixed(target)) { return null; }
    if (!isUserFolder(target) && !(target.classList.contains('os-app') && isAppKey(keyOf(target)))) { return null; }
    var icon = $('.os-app__icon', target);
    if (!icon) { return null; }
    var r = icon.getBoundingClientRect();
    var m = r.width * 0.14;
    return x > r.left + m && x < r.right - m && y > r.top + m && y < r.bottom - m ? target : null;
  }
  function setOnto(target) {
    if (drag.onto === target) { return; }
    if (drag.onto) { drag.onto.classList.remove('is-drop-target'); }
    drag.onto = target;
    if (target) { target.classList.add('is-drop-target'); drag.last = null; }
  }

  // Inside the open folder the apps make room as on a page.
  function folderHover(x, y, under) {
    var grid = drag.el.parentNode;
    var target = under.closest(folderThing);
    if (!target || target === drag.el) {
      var list = things(grid);
      var last = list[list.length - 1];
      if (!target && last && last !== drag.el) {
        var lr = last.getBoundingClientRect();
        if (y > lr.bottom || (y >= lr.top && x > lr.right)) { var at0 = snapshot(list); grid.appendChild(drag.el); glide(at0); drag.last = null; }
      }
      return;
    }
    var tr = target.getBoundingClientRect();
    var after = x > tr.left + tr.width / 2;
    if (drag.last && drag.last.target === target && drag.last.after === after) { return; }
    drag.last = { target: target, after: after };
    var at = snapshot(things(grid));
    grid.insertBefore(drag.el, after ? target.nextSibling : target);
    glide(at);
  }
  // Out of the open folder: it closes, and the app is a thing of the page that is seen from now on.
  function leaveFolder() {
    var panel = drag.panel;
    var page = pages()[currentPage()] || pages()[0];
    drag.where = 'page';
    drag.last = null;
    closeFolders();
    moveTo(drag.el, page, null);
    if (panel) { paintFolder(panel); }
    goToPage(pages().indexOf(drag.el.parentNode), false);
  }

  function moveDrag(x, y) {
    drag.ghost.style.left = (x - drag.dx) + 'px';
    drag.ghost.style.top = (y - drag.dy) + 'px';
    var under = document.elementFromPoint(x, y);
    if (drag.where === 'dock') { dockHover(x, y); return; }

    // An app of the screen over the dock: the place it would be kept.
    if (under && under.closest && under.closest('.os-dock') && dockableKey(drag.el)) {
      setOnto(null);
      clearTurn();
      cancelPending();
      drag.cell = null;
      showDockSlot(x);
      return;
    }
    hideDockSlot();

    if (drag.where === 'folder') {
      if (under && under.closest && drag.panel && under.closest('.os-folder__panel') === $('.os-folder__panel', drag.panel)) { folderHover(x, y, under); return; }
      if (drag.panel && !drag.panel.hidden) { leaveFolder(); }
    }

    var dot = under && under.closest ? under.closest('.os-dot') : null;
    if (dot) {
      dot.classList.add('is-target');
      turnTo(parseInt(dot.getAttribute('data-page-index'), 10), 'dot' + dot.getAttribute('data-page-index'));
      return;
    }
    // the edges of the strip as far as they are on the screen (it reaches out beyond the screen for the shadows)
    var box = pagesEl.getBoundingClientRect();
    var left = Math.max(box.left, 0) + 40;
    var right = Math.min(box.right, window.innerWidth) - 40;
    var now = currentPage();
    if (x < left) { turnTo(now - 1, 'left' + now); } else if (x > right) { turnTo(now + 1, 'right' + now); } else { clearTurn(); }

    // the page under the pointer by where the pages are (a thing that glides to another screen may still be drawn here, and is no hit for the page)
    var page = pages().filter(function (p) { var b = p.getBoundingClientRect(); return x >= b.left && x < b.right && y >= b.top && y < b.bottom; })[0] || null;
    if (!page) { setOnto(null); return; }
    var target = under && under.closest ? under.closest(thing) : null;
    if (target && target.parentNode !== page) { target = null; }
    setOnto(target === drag.el ? null : ontoTarget(target, x, y));
    if (drag.onto) { cancelPending(); drag.cell = null; return; }
    // The cell the thing would take: the one the top left of the copy under the pointer is nearest to; gaps allowed. A free cell takes it at once; one with
    // something on it only once the pointer rests there a moment (or it is let go there), so a thing on the way does not flee before the pointer reaches its
    // middle (where letting go makes a folder); then what is there moves aside (dropAt).
    var cell = cellAt(page, x - drag.dx, y - drag.dy);
    if (!cell) { return; }
    if (drag.cell && drag.cell.owner === cell.owner && drag.cell.c === cell.c && drag.cell.r === cell.r) { return; }
    drag.cell = cell;
    cancelPending();
    if (cellFree(drag.el, cell)) { dropAt(drag.el, cell.owner, cell.c, cell.r); return; }
    drag.pending = cell;
    drag.pendingTimer = setTimeout(function () {
      if (!drag || drag.pending !== cell) { return; }
      drag.pending = null;
      dropAt(drag.el, cell.owner, cell.c, cell.r);
    }, 250);
  }
  function cancelPending() {
    if (!drag) { return; }
    clearTimeout(drag.pendingTimer);
    drag.pending = null;
  }
  // Nothing but the thing itself on the cells it would take there.
  function cellFree(el, cell) {
    var s = spanOf(el);
    return !allThings(cell.owner).some(function (t) {
      if (t === el || !t._cell) { return false; }
      var o = spanOf(t);
      return t._cell[0] < cell.c + s.w && cell.c < t._cell[0] + o.w && t._cell[1] < cell.r + s.h && cell.r < t._cell[1] + o.h;
    });
  }

  // Back to where the drag began (Escape, or an app that was only kept in the dock).
  function putBack(d) {
    if (!d.origin.parent.isConnected) { return; }
    // the things made room on the way: a home screen that was as it comes still is
    if (d.wasDefault && pagesEl) { pagesEl.setAttribute('data-os-default', ''); }
    if (d.cellsBefore) { try { cellsAll = JSON.parse(d.cellsBefore) || {}; } catch (e) { /* keep what is there */ } }
    var at = snapshot();
    d.origin.parent.insertBefore(d.el, d.origin.next && d.origin.next.parentNode === d.origin.parent ? d.origin.next : null);
    if (d.panel) { paintFolder(d.panel); }
    flow();
    glide(at);
  }

  function endDrag(cancel) {
    var d = drag;
    drag = null;
    if (!d) { return; }
    if (d.turn) { clearTimeout(d.turn.timer); }
    $$('.os-dot.is-target').forEach(function (n) { n.classList.remove('is-target'); });
    if (!d.started) { hold(); return; }
    // let go on a cell with something on it before the pointer rested there: it takes it now
    clearTimeout(d.pendingTimer);
    if (!cancel && d.pending && !d.onto && !(dockSlot && dockSlot.parentNode)) {
      var waiting = d.pending;
      d.pending = null;
      drag = d;
      dropAt(d.el, waiting.owner, waiting.c, waiting.r);
      drag = null;
    }
    if (d.onto) { d.onto.classList.remove('is-drop-target'); }
    if (d.ghost) { d.ghost.classList.remove('is-leaving-dock'); }
    var slot = dockSlot && dockSlot.parentNode ? dockSlot : null;
    // where the copy that followed the pointer lands (nothing: it fades where it is)
    var landing = d.el;
    var changed = !cancel;
    if (cancel) {
      if (slot) { hideDockSlot(); }
      if (d.where === 'dock') { dockKept.insertBefore(d.el, d.origin.next && d.origin.next.parentNode === dockKept ? d.origin.next : null); } else { putBack(d); }
      changed = false;
    } else if (d.where === 'dock') {
      // MatOS itself (data-os-fixed) never leaves the dock by a drag: it glides back to its place
      if (d.away && fixed(d.el)) { d.el.classList.remove('is-placeholder'); if (dockKeys().join(' ') !== d.dockBefore) { dockChanged(); } } else if (d.away) { removeFromDock(d.el); landing = null; } else if (dockKeys().join(' ') !== d.dockBefore) { dockChanged(); }
      changed = false;
    } else if (slot) {
      // kept in the dock at the gap; on the screen it stays where it was
      var key = dockableKey(d.el);
      var before = slot.nextElementSibling;
      slot.remove();
      dock.classList.remove('is-target');
      putBack(d);
      keepInDock(key, before);
      landing = dockEntry(key, dockKept);
      changed = false;
    } else if (d.onto) {
      if (isUserFolder(d.onto)) { intoFolder(d.el, panelOf(d.onto)); landing = d.onto; } else { landing = makeFolder(d.onto, [d.onto, d.el]); }
      changed = false;
    }
    var ghost = d.ghost;
    var finish = function () {
      ghost.remove();
      d.el.classList.remove('is-placeholder');
    };
    var to = landing && landing.getClientRects().length ? landing.getBoundingClientRect() : null;
    if (reduced || !ghost.animate) {
      finish();
    } else if (to) {
      ghost.animate([{ left: ghost.style.left, top: ghost.style.top }, { left: to.left + 'px', top: to.top + 'px' }], { duration: 170, easing: 'cubic-bezier(.2, .9, .25, 1)' }).onfinish = finish;
    } else {
      ghost.animate([{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'scale(.4)' }], { duration: 200, easing: 'ease-in' }).onfinish = finish;
    }
    body.classList.remove('os-dragging');
    // The click that ends a drag opens nothing.
    suppressClick = true;
    markEmpty();
    if (!editing) { pruneEmptyPages(); } else { renderDots(); }
    hold();
    if (changed) {
      if (d.panel) { paintFolder(d.panel); }
      save();
    }
    // A new folder opens with its name to be given.
    if (d.onto && landing && !isUserFolder(d.onto) && isUserFolder(landing)) { openFolder(landing, true); }
  }

  document.addEventListener('pointerdown', function (e) {
    if (drag || mv || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
    var t = e.target;
    var el = t.closest ? t.closest(thing) || t.closest(folderThing) || t.closest(dockThing) : null;
    if (!el || !pagesEl || t.closest('.os-remove') || t.closest('.os-resize') || t.closest('.os-folder__name')) { return; }
    var where = el.matches(dockThing) ? 'dock' : el.matches(folderThing) ? 'folder' : 'page';
    // A finger drags only while editing; else it swipes the pages and scrolls.
    if (e.pointerType !== 'mouse' && !editing) { return; }
    drag = { el: el, id: e.pointerId, x0: e.clientX, y0: e.clientY, started: false, where: where };
  });
  document.addEventListener('pointermove', function (e) {
    if (!drag || e.pointerId !== drag.id) { return; }
    if (!drag.started) {
      if (Math.abs(e.clientX - drag.x0) + Math.abs(e.clientY - drag.y0) < 6) { return; }
      startDrag(e);
    }
    e.preventDefault();
    moveDrag(e.clientX, e.clientY);
  }, { passive: false });
  document.addEventListener('pointerup', function (e) { if (drag && e.pointerId === drag.id) { endDrag(false); } });
  document.addEventListener('pointercancel', function (e) { if (drag && e.pointerId === drag.id) { endDrag(false); } });

  // ------------------------------------------------------------------ opening things

  // An app opens in the window of the home screen unless the person chose a new tab for it in its menu (an app that cannot be framed shows the way to a tab there).
  function prefersWindow(el) {
    var key = el.getAttribute('data-app-key');
    try { return !key || localStorage.getItem(PREFS + key) !== 'tab'; } catch (e) { return true; }
  }

  // First of all clicks: the one that ends a drag or a long press opens nothing; while editing a tap does not open a thing (its minus takes it off),
  // and a tap beside the things ends editing.
  var suppressClick = false;
  // A new touch or press starts afresh (a long press may end without a click).
  window.addEventListener('pointerdown', function () { suppressClick = false; }, true);
  window.addEventListener('click', function (e) {
    if (suppressClick && !(e.target.closest && e.target.closest('.os-menu'))) { suppressClick = false; e.preventDefault(); e.stopPropagation(); return; }
    if (!editing) { return; }
    var t = e.target;
    var minus = t.closest ? t.closest('.os-remove') : null;
    if (minus) {
      e.preventDefault();
      e.stopPropagation();
      if (minus.parentNode.matches(dockThing)) { removeFromDock(minus.parentNode); } else { hide(minus.closest('[data-home-key]')); }
      return;
    }
    // The size handle of a widget: a click (or Enter) takes the next size; the click that ends a drag of it does nothing more.
    var grip = t.closest ? t.closest('.os-resize') : null;
    if (grip) { e.preventDefault(); e.stopPropagation(); nextSize(grip.parentNode); return; }
    // While editing a tap opens nothing, but a folder (to arrange what is in it).
    var tile = t.closest ? t.closest('.os-folderbtn') : null;
    if (tile && tile.matches(thing)) { e.preventDefault(); e.stopPropagation(); openFolder(tile); return; }
    if (t.closest && t.closest(thing + ', ' + folderThing + ', ' + dockThing)) { e.preventDefault(); e.stopPropagation(); return; }
    if (t.closest && t.closest('.os-editbar, .os-menu, .os-dots, .os-status, .os-bottom, .os-window, .os-folder, .os-drawer, .mat-dialog, dialog')) { return; }
    if (t.closest && t.closest('.os-desktop')) { setEditing(false); }
  }, true);

  document.addEventListener('click', function (e) {
    var el = e.target.closest ? e.target.closest('[data-window]') : null;
    if (!el || e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) { return; }
    if (el.getAttribute('target') === '_blank' && !prefersWindow(el)) { return; }
    e.preventDefault();
    var url = el.getAttribute('data-window');
    // The dock is the taskbar too: a click on the app whose window is in front puts that window away.
    var has = el.classList.contains('os-dock__app') ? windowOf(url) : null;
    if (has && has === active()) { closeDrawer('open'); minimize(has); return; }
    // About MatOS leads to the updates: the dialog closes as the window opens.
    var dialog = el.closest('dialog');
    if (dialog && dialog.open) { dialog.close(); }
    // From a menu of the status bar the window grows out of its button.
    var menu = el.closest('.os-menu');
    open(url, { source: menu ? toggleOf(menu) || el : el, title: el.getAttribute('data-title') });
  });

  // ------------------------------------------------------------------ menus: the person's, and the one of everything else (a right click, a long press)

  var appMenu = null;
  function closeMenus() {
    $$('.os-menu').forEach(function (m) { if (m !== appMenu) { m.hidden = true; } });
    $$('[data-os-menu], [data-os-sub], [data-os-bar], [data-win-menu]').forEach(function (b) { b.setAttribute('aria-expanded', 'false'); });
    // (Modern: the Start button had the menu of MatOS)
    if (drawerButton && !drawerOpen()) { drawerButton.setAttribute('aria-expanded', 'false'); }
    // the submenus of the menus of a window (the status bar) are made for each opening
    $$('[data-os-barsub]').forEach(function (m) { m.remove(); });
    barOpen = null;
    if (appMenu) { appMenu.remove(); appMenu = null; }
  }
  // The button of a menu of the status bar (for a submenu, the one of the menu it belongs to): a window opened from it grows out of there.
  function toggleOf(menu) {
    if (!menu || !menu.id) { return null; }
    var parent = menu.getAttribute('data-os-parent');
    if (parent) { return toggleOf(document.getElementById(parent)); }
    // (Modern: the menu of MatOS belongs to the Start button, the one of the status bar is not there)
    return shape().start && menu.id === 'os-brand-menu' && drawerButton ? drawerButton : $('[data-os-menu="' + menu.id + '"]');
  }
  // What a menu of the status bar offers only now (the menu of MatOS): Show the desktop while a window is in front, Close all while windows are open,
  // editing on the home screen (Done while editing).
  function prepareMenu(menu) {
    $$('[data-os-when]', menu).forEach(function (el) {
      var when = el.getAttribute('data-os-when');
      el.hidden = when === 'taskbar' ? !shape().buttons : when === 'front' ? !active() : when === 'windows' ? !wins.some(function (w) { return !w.leaving; }) : when === 'home' ? !pagesEl : false;
    });
    var edit = $('[data-os-do="edit"]', menu);
    if (edit) { edit.lastChild.textContent = editing ? 'Done' : 'Edit the home screen'; }
    $$('[data-os-classic]', menu).forEach(function (el) { el.setAttribute('href', classicPath()); });
    if (shape().buttons && $('[data-os-sub="os-programs-menu"]', menu)) { paintPrograms(); }
  }
  // Programs, in the menu of the Start button (Retro): every app the drawer All apps has, A to Z, as entries of a submenu.
  function paintPrograms() {
    var menu = document.getElementById('os-programs-menu');
    if (!menu) { return; }
    menu.innerHTML = '';
    appThings().filter(function (el) { return el.hasAttribute('data-window'); })
      .sort(function (a, b) { return titleOf(a).localeCompare(titleOf(b), undefined, { sensitivity: 'base' }); })
      .forEach(function (el) {
        var a = document.createElement('a');
        a.className = 'os-menu__item';
        a.setAttribute('role', 'menuitem');
        ['href', 'target', 'rel', 'data-window', 'data-window-name', 'data-tab', 'data-app-key', 'data-about', 'data-details'].forEach(function (n) { if (el.hasAttribute(n)) { a.setAttribute(n, el.getAttribute(n)); } });
        a.setAttribute('data-title', titleOf(el));
        var pic = $('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico', el);
        if (pic) { a.appendChild(pic.cloneNode(true)); } else { a.innerHTML = icon('apps'); }
        var name = document.createElement('span');
        name.textContent = titleOf(el);
        a.appendChild(name);
        menu.appendChild(a);
      });
  }
  // The classic view (the menu of the toolkit on the left, _Layout): the page of the window in front when it is one of MatOS, else its own home (/Home).
  // An installed app's window (another origin) has no page here, and the home screen itself is no page of the classic view.
  function classicPath() {
    var top = active();
    var path = top ? ownPath(pathOf(top) || top.url || '') : null;
    return path && path.split(/[?#]/)[0] !== '/' ? path : '/Home';
  }
  // Opens one of them. start: from the Start menu or the Start button (Modern), it takes the place of the Start menu, above the button (css/os-modern.css).
  function openStatusMenu(menu, toggle, start) {
    if (shape().start) { closeDrawer('quick'); }
    closeMenus();
    prepareMenu(menu);
    menu.classList.toggle('os-menu--start', !!start);
    menu.hidden = false;
    var button = start ? toggleOf(menu) : toggle;
    if (button) { button.setAttribute('aria-expanded', 'true'); }
    var first = $('.os-menu__item:not([hidden])', menu);
    if (first) { first.focus(); }
  }
  document.addEventListener('click', function (e) {
    var toggle = e.target.closest ? e.target.closest('[data-os-menu]') : null;
    if (toggle) {
      var menu = document.getElementById(toggle.getAttribute('data-os-menu'));
      if (menu.hidden) { openStatusMenu(menu, toggle, !!toggle.closest('[data-os-drawer]')); } else { closeMenus(); }
      return;
    }
    var sub = e.target.closest ? e.target.closest('[data-os-sub]') : null;
    // (the pointer resting on it opened it already: a click keeps it open and goes into it)
    if (sub) { openSub(sub, true); return; }
    var act = e.target.closest ? e.target.closest('[data-os-do]') : null;
    if (act) {
      closeMenus();
      var what = act.getAttribute('data-os-do');
      if (what === 'desktop') { showDesktop(); } else if (what === 'close-all') { closeAll(); } else if (what === 'edit') { setEditing(!editing); } else if (what === 'widgets') { openGallery(); } else if (what === 'apps') { openDrawer({}); }
      return;
    }
    var about = e.target.closest ? e.target.closest('[data-os-about]') : null;
    if (about) {
      closeMenus();
      var dialog = document.getElementById(about.getAttribute('data-os-about'));
      if (dialog && typeof dialog.showModal === 'function' && !dialog.open) { dialog.showModal(); }
      return;
    }
    if (!(e.target.closest && e.target.closest('.os-menu'))) { closeMenus(); }
  });

  // A submenu (Settings in the menu of MatOS): beside its entry, opened by the pointer resting on it, a click or the right arrow.
  function subOf(btn) { return document.getElementById(btn.getAttribute('data-os-sub')); }
  function subOpen(btn) { var m = subOf(btn); return !!m && !m.hidden; }
  function openSub(btn, focus) {
    var m = subOf(btn);
    if (!m) { return; }
    m.hidden = false;
    btn.setAttribute('aria-expanded', 'true');
    var r = btn.getBoundingClientRect();
    var w = m.offsetWidth, h = m.offsetHeight;
    // beside its entry; where there is no room for that (a phone), just below it, a little indented, over the entries that follow
    var gap = shape().buttons ? -2 : 6;
    var beside = r.right + gap + w <= window.innerWidth - 8;
    var left = beside ? r.right + gap : r.left - w - 6 >= 8 ? r.left - w - 6 : Math.min(r.left + 24, window.innerWidth - w - 8);
    var top = beside || r.left - w - 6 >= 8 ? r.top - 6 : r.bottom + 2;
    m.style.left = Math.max(8, left) + 'px';
    m.style.top = Math.max(8, Math.min(top, (barBelow() ? area().bottom : window.innerHeight - 8) - h)) + 'px';
    if (focus) { var first = $('.os-menu__item', m); if (first) { first.focus(); } }
  }
  function closeSub(btn, focus) {
    var m = subOf(btn);
    if (m) { m.hidden = true; }
    btn.setAttribute('aria-expanded', 'false');
    if (focus) { btn.focus(); }
  }
  document.addEventListener('pointerover', function (e) {
    if (e.pointerType !== 'mouse' || !e.target.closest) { return; }
    var entry = e.target.closest('.os-menu__item');
    var menu = entry && entry.closest('.os-menu');
    if (!menu || menu.getAttribute('data-os-parent')) { return; }
    $$('[data-os-sub]', menu).forEach(function (b) { if (b === entry) { if (!subOpen(b)) { openSub(b, false); } } else if (subOpen(b)) { closeSub(b); } });
  });

  function icon(name) {
    return '<svg class="mat-icon" aria-hidden="true" focusable="false"><use href="#mat-i-' + name + '"></use></svg>';
  }
  function item(iconName, text, attrs) {
    var b = document.createElement(attrs.href ? 'a' : 'button');
    b.className = 'os-menu__item' + (attrs.danger ? ' os-menu__item--danger' : '');
    b.setAttribute('role', attrs.radio ? 'menuitemradio' : attrs.check != null ? 'menuitemcheckbox' : 'menuitem');
    if (!attrs.href) { b.type = 'button'; }
    Object.keys(attrs).forEach(function (k) { if (k !== 'check' && k !== 'run' && k !== 'radio' && k !== 'danger' && attrs[k] != null) { b.setAttribute(k, attrs[k]); } });
    if (attrs.check != null) { b.setAttribute('aria-checked', attrs.check ? 'true' : 'false'); }
    b.innerHTML = (iconName ? icon(iconName) : '<span class="os-menu__blank" aria-hidden="true"></span>') + '<span></span>';
    b.lastChild.textContent = text;
    if (attrs.run) { b.addEventListener('click', function (e) { e.preventDefault(); closeMenus(); attrs.run(); }); }
    return b;
  }
  function sep(menu) {
    var last = menu.lastElementChild;
    if (!last || last.classList.contains('os-menu__sep') || last.classList.contains('os-menu__head')) { return; }
    var s = document.createElement('div');
    s.className = 'os-menu__sep';
    s.setAttribute('role', 'separator');
    menu.appendChild(s);
  }
  function heading(menu, text) {
    var h = document.createElement('div');
    h.className = 'os-menu__label';
    h.setAttribute('aria-hidden', 'true');
    h.textContent = text;
    menu.appendChild(h);
  }
  function newMenu(name, pic, sub) {
    closeMenus();
    var menu = document.createElement('div');
    menu.className = 'os-menu';
    menu.setAttribute('role', 'menu');
    menu.setAttribute('aria-label', name || 'Menu');
    if (name) {
      var head = document.createElement('div');
      head.className = 'os-menu__head';
      if (pic) { head.appendChild(pic.cloneNode(true)); }
      var label = document.createElement('div');
      label.innerHTML = '<strong></strong><small></small>';
      label.firstChild.textContent = name;
      label.lastChild.textContent = sub || '';
      head.appendChild(label);
      menu.appendChild(head);
    }
    return menu;
  }
  function showMenu(menu, x, y) {
    var last = menu.lastElementChild;
    if (last && last.classList.contains('os-menu__sep')) { last.remove(); }
    body.appendChild(menu);
    appMenu = menu;
    var w = menu.offsetWidth, h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(x, window.innerWidth - w - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(y, window.innerHeight - h - 8)) + 'px';
    var first = $('.os-menu__item', menu);
    if (first) { first.focus(); }
  }

  // The entries of an app: open it here or in a tab, always in a tab, its quick actions, its details and settings in MatOS.
  // withWindows: the menu has the entries of its windows above (windowEntries): showing it and a new tab are there already.
  function appEntries(menu, el, withWindows) {
    var name = el.getAttribute('data-title') || '';
    var tab = el.getAttribute('data-tab') || '';
    var key = el.getAttribute('data-app-key');
    var target = el.getAttribute('data-window');
    var has = windowOf(target);
    if (!withWindows) { menu.appendChild(item('monitor', has ? 'Show its window' : 'Open', { run: function () { open(target, { source: el, title: name }); } })); }
    if (has) { menu.appendChild(item('plus', 'New window', { run: function () { open(target, { source: el, title: name, fresh: true }); } })); }
    if (!withWindows) { menu.appendChild(item('external', 'Open in a new tab', { run: function () { window.open(tab || target, '_blank', 'noopener'); } })); }
    if (key && tab) {
      var inTab = !prefersWindow(el);
      menu.appendChild(item('check', 'Always open in a new tab', {
        check: inTab,
        run: function () { try { if (inTab) { localStorage.removeItem(PREFS + key); } else { localStorage.setItem(PREFS + key, 'tab'); } } catch (e) { /* private mode */ } }
      }));
    }
    // The quick actions of an app (contract 2, contributes.quickActions): an address of the app, opened like the app itself (a tab, or the window when it prefers it).
    var quick = [];
    try { quick = JSON.parse(el.getAttribute('data-quick') || '[]'); } catch (err) { quick = []; }
    quick = Array.isArray(quick) ? quick.filter(function (q) { return q && typeof q.label === 'string' && typeof q.window === 'string' && q.window.charAt(0) === '/' && q.window.charAt(1) !== '/'; }) : [];
    if (quick.length) {
      sep(menu);
      quick.forEach(function (q) {
        var qicon = /^[a-z0-9-]+$/.test(q.icon || '') ? q.icon : 'arrow-right';
        var qtab = typeof q.tab === 'string' && /^https?:\/\//.test(q.tab) ? q.tab : null;
        menu.appendChild(item(qicon, q.label, {
          run: function () {
            if (qtab && !prefersWindow(el)) { window.open(qtab, '_blank', 'noopener'); } else { open(q.window, { app: target, navigate: true, source: el, title: name }); }
          }
        }));
      });
    }
    var details = el.getAttribute('data-details');
    var manage = el.getAttribute('data-manage');
    var about = ownPath(el.getAttribute('data-about') || '');
    if (about === target) { about = null; }
    if (details || manage || about) {
      sep(menu);
      if (about) { menu.appendChild(item('info', aboutText(name), { run: function () { open(about, { source: el, title: aboutText(name) }); } })); }
      if (details) { menu.appendChild(item(about ? 'list' : 'info', 'Details', { run: function () { open(details, { source: el, title: name }); } })); }
      if (manage) { menu.appendChild(item('sliders', 'Manage', { run: function () { open(manage, { source: el, title: name }); } })); }
    }
  }

  // A link inside a widget (an engine, a row of a list) or the widget itself: open it here or in a tab.
  function linkEntries(menu, link, widget) {
    var target = link.getAttribute('data-window');
    var title = link.getAttribute('data-title') || '';
    var row = $('.os-wlist__title, .os-engine__name', link);
    var what = link === widget ? 'Open' : 'Open ' + (row ? row.textContent : title);
    menu.appendChild(item('monitor', what, { run: function () { open(target, { source: widget, title: title }); } }));
    menu.appendChild(item('external', 'Open in a new tab', { run: function () { window.open(link.getAttribute('data-tab') || target, '_blank', 'noopener'); } }));
  }

  function editEntry(menu) {
    sep(menu);
    menu.appendChild(item(editing ? 'check' : 'edit', editing ? 'Done' : 'Edit the home screen', { run: function () { setEditing(!editing); } }));
  }

  // What every thing on a page has: move it (one place, to another page), its size (a widget), take it off the screen, edit the home screen.
  function thingEntries(menu, el) {
    var p = pages();
    var here = p.indexOf(el.parentNode);
    var list = things(el.parentNode);
    var at = list.indexOf(el);
    var moves = [];
    if (at > 0) { moves.push(item('chevron-left', 'One place back', { run: function () { moveBy(el, -1); } })); }
    if (at < list.length - 1) { moves.push(item('chevron-right', 'One place on', { run: function () { moveBy(el, 1); } })); }
    p.forEach(function (page, i) {
      if (i !== here) { moves.push(item('arrow-right', 'To page ' + (i + 1), { run: function () { moveToPage(el, i); } })); }
    });
    if (!(list.length === 1 && here === p.length - 1)) {
      moves.push(item('plus', 'To a new page', { run: function () { moveToPage(el, pages().length); } }));
    }
    if (moves.length) {
      sep(menu);
      heading(menu, 'Move');
      moves.forEach(function (m) { menu.appendChild(m); });
    }
    var sizes = (el.getAttribute('data-sizes') || '').split(' ').filter(Boolean);
    if (sizes.length > 1) {
      sep(menu);
      heading(menu, 'Size');
      var labels = { small: 'Small', medium: 'Medium', wide: 'Wide' };
      sizes.forEach(function (s) {
        menu.appendChild(item(null, labels[s] || s, { radio: true, check: el.getAttribute('data-size') === s, run: function () { setSize(el, s); } }));
      });
    }
    if (fixed(el)) { editEntry(menu); return; }
    folderEntries(menu, el);
    sep(menu);
    keepEntry(menu, el);
    menu.appendChild(item('eye-off', isWidget(el) ? 'Remove widget' : 'Remove from the home screen', { run: function () { hide(el); } }));
    editEntry(menu);
  }

  function hiddenEntries(menu) {
    var hidden = hiddenBox ? things(hiddenBox).filter(function (el) { return !isWidget(el); }) : [];
    if (!hidden.length) { return; }
    sep(menu);
    heading(menu, 'Show again');
    hidden.forEach(function (el) { menu.appendChild(item('plus', nameOf(el), { run: function () { restore(el); } })); });
  }
  function openHiddenMenu(x, y) {
    var menu = newMenu();
    menu.setAttribute('aria-label', 'Show again');
    hiddenEntries(menu);
    showMenu(menu, x, y);
  }

  // The empty screen, the status bar: the home screen itself.
  function openScreenMenu(x, y) {
    var menu = newMenu();
    menu.setAttribute('aria-label', 'Home screen');
    menu.appendChild(item(editing ? 'check' : 'edit', editing ? 'Done' : 'Edit the home screen', { run: function () { setEditing(!editing); } }));
    if (pagesEl) { menu.appendChild(item('plus', 'Add a page', { run: function () { setEditing(true); createPage(); goToPage(pages().length - 1, true); } })); }
    if (gallery && pagesEl) { menu.appendChild(item('grid', 'Add a widget', { run: openGallery })); }
    if (drawer && pagesEl) { menu.appendChild(item('apps', 'All apps', { run: function () { openDrawer({}); } })); }
    hiddenEntries(menu);
    sep(menu);
    menu.appendChild(item('image', 'Look and wallpaper', { run: function () { open('/Account/Profile?tab=home', { title: 'Look and wallpaper' }); } }));
    if (pagesEl && pagesEl.hasAttribute('data-os-admin')) {
      menu.appendChild(item('store', 'Install an app', { run: function () { open('/Store', { title: 'Store' }); } }));
      menu.appendChild(item('settings', 'Settings', { run: function () { open('/Settings', { title: 'Settings' }); } }));
    }
    if (wins.length) {
      sep(menu);
      if (active()) { menu.appendChild(item('home', 'Show the desktop', { run: showDesktop })); }
      menu.appendChild(item('x', wins.length === 1 ? 'Close the window' : 'Close all ' + wins.length + ' windows', { run: closeAll }));
    }
    sep(menu);
    menu.appendChild(item('refresh', 'Reload', { run: function () { location.reload(); } }));
    if (pagesEl) { menu.appendChild(item('restore', 'Reset the home screen', { danger: true, run: resetLayout })); }
    showMenu(menu, x, y);
  }

  // A window (its bar, its icon in the dock): what its buttons do, and where it goes.
  function openWindowMenu(w, x, y) {
    var menu = newMenu(w.title || 'Window', w.iconEl.firstElementChild, 'Window');
    if (w.min || w !== active()) { menu.appendChild(item('monitor', 'Bring to the front', { run: function () { show(w); } })); sep(menu); }
    if (!w.backBtn.disabled) { menu.appendChild(item('chevron-left', 'Back', { run: function () { goBack(w); } })); }
    if (w.about) { menu.appendChild(item('info', aboutText(w.title), { run: function () { openAbout(w); } })); }
    menu.appendChild(item('refresh', 'Reload', { run: function () { reloadWindow(w); } }));
    menu.appendChild(item('external', 'Open in a new tab', { run: function () { windowInTab(w); } }));
    if (!phone.matches) {
      sep(menu);
      heading(menu, 'Place');
      menu.appendChild(item(null, 'Fill the screen', { check: w.mode === 'max', run: function () { setMode(w, 'max'); } }));
      menu.appendChild(item(null, 'Left half', { check: w.mode === 'left', run: function () { setMode(w, 'left'); } }));
      menu.appendChild(item(null, 'Right half', { check: w.mode === 'right', run: function () { setMode(w, 'right'); } }));
    }
    sep(menu);
    if (!w.min) { menu.appendChild(item('minus', 'Put away (the app stays open)', { run: function () { minimize(w); } })); }
    menu.appendChild(item('x', 'Close', { run: function () { close(w); } }));
    if (wins.length > 1) { menu.appendChild(item('x', 'Close all ' + wins.length + ' windows', { danger: true, run: closeAll })); }
    showMenu(menu, x, y);
  }

  // The windows an icon has open (the owner's wish of 2026-12-01: "a right click on an open app's icon: close it, its menu, to the front, full screen"): the
  // windows of its app (data-window is the app of a window), on the home screen, in the dock and the taskbar and in the drawer, like the dock of a Mac.
  function windowsOfIcon(el) {
    var app = el && el.getAttribute ? el.getAttribute('data-window') : null;
    return app ? wins.filter(function (w) { return w.app === app && !w.leaving; }) : [];
  }
  // What the buttons of its window do, at the top of the menu of an icon: the window in front among them (else the first) is the one meant. before: what
  // happens first (the drawer goes).
  function windowEntries(menu, list, before) {
    var w = list.filter(function (o) { return o === active(); })[0] || list[0];
    var act = function (fn) { return function () { if (before) { before(); } fn(); }; };
    heading(menu, list.length > 1 ? list.length + ' windows' : 'Window');
    if (w.min || w !== active()) { menu.appendChild(item('monitor', w.min ? 'Show' : 'Bring to the front', { run: act(function () { show(w); }) })); }
    if (!w.min) { menu.appendChild(item('minus', 'Minimize', { run: act(function () { minimize(w); }) })); }
    if (!phone.matches) { menu.appendChild(item(w.mode === 'max' ? 'restore' : 'plus', w.mode === 'max' ? 'Restore' : 'Fill the screen', { run: act(function () { setMode(w, 'max'); }) })); }
    menu.appendChild(item('refresh', 'Reload', { run: act(function () { reloadWindow(w); }) }));
    menu.appendChild(item('external', 'Open in a new tab', { run: act(function () { windowInTab(w); }) }));
    if (list.length > 1) {
      menu.appendChild(item('x', 'Close all ' + list.length + ' windows', { run: act(function () { list.slice().forEach(close); }) }));
    } else {
      menu.appendChild(item('x', 'Close window', { run: act(function () { close(w); }) }));
    }
    sep(menu);
  }

  var appSelector = '.os-app[data-window], .os-dock__app[data-window]';
  function openMenuFor(target, x, y) {
    // Modern: the Start button has the menu of MatOS, as the button in the foot of the Start menu does
    if (shape().start && target.closest('[data-os-drawer-open]')) { openStatusMenu(document.getElementById('os-brand-menu'), null, true); return; }
    var bar = target.closest('.os-window__bar');
    var entry = target.closest('.os-dock__win');
    var ofWindow = bar ? byEl(bar.closest('.os-window')) : entry ? byId(entry.getAttribute('data-win-id')) : null;
    if (ofWindow) { openWindowMenu(ofWindow, x, y); return; }
    // the drawer All apps: an app has its own menu there, the rest of it none
    var entry = target.closest(drawerEntry);
    if (entry) { openDrawerMenu(entry, x, y); return; }
    if (target.closest('.os-drawer')) { return; }
    var el = target.closest(thing) || target.closest(appSelector) || target.closest('.os-dock__app[data-os-center]') || target.closest('.os-folderbtn');
    if (!el) { if (target.closest('.os-dock')) { openDockMenu(x, y); } else { openScreenMenu(x, y); } return; }
    var isApp = el.matches(appSelector);
    var pic = el.querySelector('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico, :scope > .os-ico, :scope > .mv-appicon');
    var name = isApp ? (el.getAttribute('data-title') || '') : nameOf(el);
    var sub = isApp ? (el.getAttribute('data-sub') || (el.getAttribute('title') ? el.getAttribute('title').split(' · ').slice(1).join(' · ') : 'MatOS')) : el.classList.contains('os-folderbtn') ? 'Folder' : 'Widget';
    if (fixed(el)) { sub = 'MatOS'; }
    var menu = newMenu(name, pic, sub);
    var open = isApp ? windowsOfIcon(el) : [];
    if (open.length) { windowEntries(menu, open); }
    if (isApp) {
      appEntries(menu, el, open.length > 0);
    } else if (el.hasAttribute('data-os-center')) {
      menu.appendChild(item('monitor', 'Open', { run: function () { openCenter(); } }));
    } else if (el.classList.contains('os-folderbtn')) {
      menu.appendChild(item('folder-open', 'Open', { run: function () { openFolder(el); } }));
      if (isUserFolder(el)) {
        menu.appendChild(item('edit', 'Rename', { run: function () { openFolder(el, true); } }));
        menu.appendChild(item('trash', things(gridOf(panelOf(el))).length ? 'Delete the folder (its apps stay)' : 'Delete the folder', { danger: true, run: function () { deleteFolder(el); } }));
      }
    } else {
      var link = target.closest('[data-window]');
      if (link && el.contains(link)) { linkEntries(menu, link, el); }
    }
    if (el.matches(thing)) {
      thingEntries(menu, el);
    } else if (el.matches(folderThing)) {
      folderItemEntries(menu, el);
    } else if (el.matches(dockThing)) {
      dockEntries(menu, el);
    } else if (!el.closest('.os-folder')) {
      editEntry(menu);
    }
    showMenu(menu, x, y);
  }

  // Keep in Dock: a tick, as on a Mac; once more takes it out.
  function keepEntry(menu, el) {
    var key = dockableKey(el);
    if (!key) { return; }
    var kept = inDock(key);
    menu.appendChild(item(null, 'Keep in Dock', { check: kept, run: function () { if (kept) { removeFromDock(dockEntry(key, dockKept)); } else { keepInDock(key); } } }));
  }
  // An app of a page into a folder: one of the person, or a new one where the app is.
  function folderEntries(menu, el) {
    if (!isAppKey(keyOf(el)) || !foldersBox || fixed(el)) { return; }
    sep(menu);
    heading(menu, 'Folder');
    folderPanels().slice(0, 8).forEach(function (panel) {
      menu.appendChild(item('folder', 'Into ' + folderName(panel), { run: function () { intoFolder(el, panel); } }));
    });
    menu.appendChild(item('plus', 'Into a new folder', { run: function () { var tile = makeFolder(el, [el]); if (tile) { openFolder(tile, true); } } }));
  }
  // An app in a folder of the person: its place in the folder, out of it, the dock, off the screen.
  function folderItemEntries(menu, el) {
    var list = things(el.parentNode);
    var at = list.indexOf(el);
    sep(menu);
    heading(menu, 'Move');
    if (at > 0) { menu.appendChild(item('chevron-left', 'One place back', { run: function () { moveBy(el, -1); } })); }
    if (at < list.length - 1) { menu.appendChild(item('chevron-right', 'One place on', { run: function () { moveBy(el, 1); } })); }
    menu.appendChild(item('arrow-up', 'Out of the folder', { run: function () { outOfFolder(el); } }));
    sep(menu);
    keepEntry(menu, el);
    menu.appendChild(item('eye-off', 'Remove from the home screen', { run: function () { hide(el); } }));
    editEntry(menu);
  }
  // An icon of the dock: out of it, or the dock as it comes.
  function dockEntries(menu, el) {
    sep(menu);
    if (!fixed(el)) { menu.appendChild(item('minus', 'Remove from Dock', { run: function () { removeFromDock(el); } })); }
    if (dock.hasAttribute('data-dock-custom')) { menu.appendChild(item('restore', 'Reset the Dock', { run: resetDock })); }
    editEntry(menu);
  }
  // The dock beside its icons.
  function openDockMenu(x, y) {
    var menu = newMenu();
    menu.setAttribute('aria-label', 'Dock');
    heading(menu, 'Dock');
    if (dock.hasAttribute('data-dock-custom')) { menu.appendChild(item('restore', 'Reset the Dock', { run: resetDock })); }
    if (wins.length) {
      if (active()) { menu.appendChild(item('home', 'Show the desktop', { run: showDesktop })); }
      menu.appendChild(item('x', wins.length === 1 ? 'Close the window' : 'Close all ' + wins.length + ' windows', { run: closeAll }));
    }
    editEntry(menu);
    showMenu(menu, x, y);
  }

  document.addEventListener('contextmenu', function (e) {
    // Shift with the right click: the browser's own menu; a field keeps it (to paste); the window's page has its own.
    if (e.shiftKey) { return; }
    var t = e.target;
    if (!t.closest || t.closest('input, textarea, select, [contenteditable="true"], .os-window__frame, .os-gallery, dialog')) { return; }
    e.preventDefault();
    if (t.closest('.os-menu') || drag) { return; }
    var x = e.clientX, y = e.clientY;
    // The key for the menu (or Shift+F10) has no pointer: the menu opens below what has the focus.
    if (!x && !y) { var r = t.getBoundingClientRect(); x = r.left; y = r.bottom + 6; }
    if (editing && t.closest(thing + ', ' + folderThing + ', ' + dockThing) && e.pointerType === 'touch') { return; }
    openMenuFor(t, x, y);
  });

  // A long press on a touch screen: the menu (while editing, a press on a thing is the start of dragging it), and the tap that ends it opens nothing.
  var press = null;
  document.addEventListener('pointerdown', function (e) {
    if (e.pointerType === 'mouse') { return; }
    // a second finger is no long press (a pinch, a tap with two): nothing waits, nothing is held
    cancelPress();
    if (!e.isPrimary) { return; }
    var t = e.target;
    if (!t.closest || t.closest('input, textarea, select, .os-menu, .os-window__frame, .os-editbar, .os-gallery, .os-drawer, dialog')) { return; }
    if (editing && t.closest(thing + ', ' + folderThing + ', ' + dockThing)) { return; }
    if (!t.closest('.os-desktop, .os-bottom, .os-window__bar, .os-folder, .os-status')) { return; }
    var x = e.clientX, y = e.clientY;
    var mine = press = {
      x: x, y: y, lx: x, ly: y, timer: setTimeout(function () {
        if (press !== mine) { return; }
        press = null;
        suppressClick = true;
        var el = t.closest(thing) || t.closest(appSelector);
        var r = el ? el.getBoundingClientRect() : null;
        openMenuFor(t, r ? r.left : x, r ? r.bottom + 8 : y);
        // Still held, it can be moved like on a phone: the finger moves on, the menu closes, editing begins and the thing follows (pointermove below).
        var movable = pagesEl ? t.closest(thing) || t.closest(folderThing) || t.closest(dockThing) : null;
        // (measured from where the finger is now, not where it first touched: a finger that drifted a little must not drag at once)
        if (movable) { held = { el: movable, id: e.pointerId, x: mine.lx, y: mine.ly, where: movable.matches(dockThing) ? 'dock' : movable.matches(folderThing) ? 'folder' : 'page' }; }
      }, 480)
    };
  });
  // a thing held after a long press (its menu open): moving the finger drags it
  var held = null;
  function cancelPress() { if (press) { clearTimeout(press.timer); press = null; } held = null; }
  document.addEventListener('pointerup', cancelPress);
  document.addEventListener('pointercancel', cancelPress);
  document.addEventListener('pointermove', function (e) {
    if (press) { press.lx = e.clientX; press.ly = e.clientY; }
    if (press && Math.abs(e.clientX - press.x) + Math.abs(e.clientY - press.y) > 12) { cancelPress(); }
    if (held && e.pointerId === held.id && !drag && Math.abs(e.clientX - held.x) + Math.abs(e.clientY - held.y) > 14) {
      var h = held;
      held = null;
      setEditing(true);
      drag = { el: h.el, id: h.id, x0: h.x, y0: h.y, started: false, where: h.where };
      startDrag(e);
      moveDrag(e.clientX, e.clientY);
    }
  });
  // while a thing is held or dragged by a finger the page does not scroll or swipe under it (a touch the browser took for itself would end the drag)
  document.addEventListener('touchmove', function (e) { if (held || (drag && drag.id !== undefined && editing)) { e.preventDefault(); } }, { passive: false });

  // ------------------------------------------------------------------ the keyboard: menus, pages, editing

  document.addEventListener('keydown', function (e) {
    var t = e.target;
    var inMenu = t.closest && t.closest('.os-menu');
    // A submenu: the right arrow on its entry opens it, the left arrow or Escape in it goes back to that entry.
    if (inMenu && t.hasAttribute && t.hasAttribute('data-os-sub') && e.key === 'ArrowRight') { e.preventDefault(); openSub(t, true); return; }
    var parentOf = inMenu && inMenu.getAttribute('data-os-parent');
    if (parentOf && (e.key === 'ArrowLeft' || e.key === 'Escape')) {
      var back = $('[data-os-sub="' + inMenu.id + '"]');
      e.preventDefault();
      if (back) { closeSub(back, true); }
      return;
    }
    if (inMenu && /^(ArrowDown|ArrowUp|Home|End)$/.test(e.key)) {
      var entries = $$('.os-menu__item, .os-menu__theme [data-theme-set]', inMenu).filter(function (b) { return b.offsetParent !== null; });
      var i = entries.indexOf(t);
      var next = e.key === 'Home' ? 0 : e.key === 'End' ? entries.length - 1 : e.key === 'ArrowDown' ? (i + 1) % entries.length : (i - 1 + entries.length) % entries.length;
      if (entries[next]) { e.preventDefault(); entries[next].focus(); }
      return;
    }
    if (e.key === 'Escape') {
      if (drag) { endDrag(true); return; }
      if (gallery && !gallery.hidden) { closeGallery(); return; }
      var hadMenu = !!appMenu || $$('.os-menu').some(function (m) { return !m.hidden; });
      closeMenus();
      if (drawerOpen()) {
        // a menu of the drawer closes first (the focus goes back to its app), then the text of the search, then the drawer
        if (hadMenu) { var back = drawerGrid && $('[tabindex="0"]', drawerGrid); if (back) { back.focus(); } } else if (t === drawerFind && drawerFind.value) { drawerFind.value = ''; filterDrawer(); } else { closeDrawer(); }
        return;
      }
      if (!hadMenu && editing) { setEditing(false); }
      return;
    }
    if (!pagesEl || drawerOpen() || (t && t.closest && t.closest('.os-window')) || e.ctrlKey || e.metaKey || e.altKey || (t && (t.isContentEditable || /^(input|textarea|select)$/i.test(t.tagName)))) { return; }
    // While editing, Delete takes the thing that has the focus off the screen (an icon of the dock: out of the dock).
    if (editing && (e.key === 'Delete' || e.key === 'Backspace') && t.matches && t.matches(thing + ', ' + folderThing + ', ' + dockThing)) {
      e.preventDefault();
      var nextOne = t.nextElementSibling;
      if (t.matches(dockThing)) { removeFromDock(t); } else { hide(t); }
      if (nextOne && nextOne.focus) { nextOne.focus(); }
      return;
    }
    // While editing, the arrow keys move the thing that has the focus one cell (what is there moves aside); past the bottom of a screen it goes on to the next.
    var step = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
    if (editing && step && !e.shiftKey && t.matches && t.matches(thing)) {
      e.preventDefault();
      nudge(t, step[0], step[1]);
      return;
    }
    if ((e.key === 'ArrowLeft' || e.key === 'ArrowRight') && pages().length > 1 && !inMenu) {
      e.preventDefault();
      goToPage(currentPage() + (e.key === 'ArrowRight' ? 1 : -1), true);
    }
  });

  // ------------------------------------------------------------------ folders (System: the engines, and the person's), like the folders of a phone

  function closeFolders() {
    endRenames();
    $$('.os-folder').forEach(function (f) {
      if (!f.hidden) {
        f.hidden = true;
        var btn = $('[data-os-folder="' + f.id + '"]');
        if (btn) { btn.setAttribute('aria-expanded', 'false'); }
      }
    });
  }
  document.addEventListener('click', function (e) {
    var btn = e.target.closest ? e.target.closest('[data-os-folder]') : null;
    if (btn) { openFolder(btn); return; }
    // the name of an open folder of the person: a click renames it
    var name = e.target.closest ? e.target.closest('[data-folder-title]') : null;
    if (name) { startRename(name.closest('[data-folder-key]')); return; }
    // a click beside the panel closes the folder
    var shown = e.target.closest ? e.target.closest('.os-folder') : null;
    if (shown && !e.target.closest('.os-folder__panel')) { closeFolders(); }
  });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') { closeFolders(); } });

  // ------------------------------------------------------------------ All apps: the drawer, like the one of a phone

  // Every app the person may use in one grid, A to Z: the apps of the pages, of the folders, those taken off the screen and those that start off it (the parts of
  // MatOS of the dock and the engines, data-os-spare: HomeLayout.Arrange, offScreen). An entry is a copy of the app's thing (its key, its icon, its menu); the
  // thing itself stays where it is until the drawer moves it: onto the page that is seen (Add to home screen, a drag) or into the dock (Keep in Dock, a drag).
  // It slides up from the button in the dock, a swipe up, the search above the dock and the menus; Escape, a swipe down, a click beside the apps, Back and
  // anything it opens close it. The keys: the arrows move in the grid, Tab stays in the drawer, the key / goes to its search.
  var drawer = $('[data-os-drawer]');
  var spareBox = $('[data-os-spare]');
  var drawerGrid = drawer ? $('[data-os-drawer-grid]', drawer) : null;
  var drawerFind = drawer ? $('[data-os-drawer-find]', drawer) : null;
  var drawerSheet = drawer ? $('[data-os-drawer-sheet]', drawer) : null;
  var drawerButton = $('[data-os-drawer-open]');
  var drawerEntry = '.os-drawer__grid > [data-home-key]';
  var drawerFrom = null;
  var drawerClosing = null;
  var drawerPop = false;
  var drawerDrag = null;
  var pull = null;
  function drawerOpen() { return !!drawer && !drawer.hidden && !drawerClosing; }

  // The app things of the home screen, wherever they are; a key is in one place only (a page, a folder, off the screen, waiting off it).
  function appThings() {
    var roots = pages().concat(folderPanels().map(gridOf), hiddenBox ? [hiddenBox] : [], spareBox ? [spareBox] : []);
    var all = [];
    roots.forEach(function (root) {
      things(root).forEach(function (el) { if (isAppKey(keyOf(el)) && el.matches('.os-app[data-window], .os-app[data-os-center]')) { all.push(el); } });
    });
    return all;
  }
  function thingOf(key) { return appThings().filter(function (el) { return keyOf(el) === key; })[0] || null; }
  // Where an app is: on a page, in a folder that is on a page, or off the screen (taken off it, never put there, in a folder that is off it).
  function placeOf(el) {
    if (!el) { return 'off'; }
    if (el.closest('.os-page')) { return 'page'; }
    var panel = el.closest('[data-folder-key]');
    var tile = panel ? tileOf(panel) : null;
    return tile && tile.closest('.os-page') ? 'folder' : 'off';
  }
  function titleOf(el) { return el.getAttribute('data-title') || nameOf(el); }

  function paintDrawer() {
    if (!drawerGrid) { return; }
    var list = appThings().sort(function (a, b) { return titleOf(a).localeCompare(titleOf(b), undefined, { sensitivity: 'base' }); });
    drawerGrid.innerHTML = '';
    list.forEach(function (el) {
      var c = el.cloneNode(true);
      $$('.os-remove, .os-resize', c).forEach(function (n) { n.remove(); });
      $$('[id]', c).forEach(function (n) { n.removeAttribute('id'); });
      ['id', 'hidden', 'style', 'aria-expanded'].forEach(function (a) { c.removeAttribute(a); });
      c.classList.remove('is-placeholder', 'is-drop-target');
      setCell(c, null);
      c.setAttribute('tabindex', '-1');
      c.setAttribute('data-drawer-place', placeOf(el));
      drawerGrid.appendChild(c);
    });
    filterDrawer();
    markRunning(active());
  }
  // (the app MatOS is shown on a phone only, css/os.css: elsewhere it is no hit of the search and takes no key)
  function drawerItems() { return drawerGrid ? $$(':scope > [data-home-key]', drawerGrid).filter(function (a) { return !a.hidden && (phone.matches || !fixed(a)); }) : []; }
  // One app of the grid takes the Tab (the arrows move it): the one given, else the first that is seen.
  function rove(to) {
    if (!drawerGrid) { return; }
    $$(':scope > [data-home-key]', drawerGrid).forEach(function (a) { a.setAttribute('tabindex', '-1'); });
    var one = to || drawerItems()[0];
    if (one) { one.setAttribute('tabindex', '0'); }
  }
  function filterDrawer() {
    var q = drawerFind ? drawerFind.value.trim().toLowerCase() : '';
    $$(':scope > [data-home-key]', drawerGrid).forEach(function (a) {
      var words = (a.getAttribute('data-name') || '') + ' ' + titleOf(a).toLowerCase();
      a.hidden = q !== '' && words.indexOf(q) === -1;
    });
    var none = $('[data-os-drawer-none]', drawer);
    if (none) { none.hidden = drawerItems().length > 0; }
    rove(null);
  }

  // opts.query: what was typed (the search above the dock); opts.touch: opened by a finger (the keyboard of a phone stays down: the focus goes to the first app).
  function openDrawer(opts) {
    if (!drawer || !pagesEl) { return; }
    opts = opts || {};
    if (drawerOpen()) {
      if (opts.query != null && drawerFind) { drawerFind.value = opts.query; filterDrawer(); drawerFind.focus(); }
      return;
    }
    if (drawerClosing) { drawerClosing(true); }
    drawerFrom = document.activeElement;
    closeMenus();
    closeFolders();
    closeGallery();
    if (drawerFind) { drawerFind.value = opts.query || ''; }
    paintDrawer();
    drawer.hidden = false;
    if (drawerButton) { drawerButton.setAttribute('aria-expanded', 'true'); }
    drawerGrid.scrollTop = 0;
    // Back closes it, as on a phone: a step in the history of the tab (the address stays as it is)
    try { if (!(history.state && history.state.osDrawer)) { history.pushState({ os: 1, osDrawer: 1 }, '', location.href); } } catch (e) { /* no history */ }
    var first = $('[tabindex="0"]', drawerGrid);
    if (opts.touch && first) { first.focus({ preventScroll: true }); } else if (drawerFind) {
      drawerFind.focus();
      var end = drawerFind.value.length;
      try { drawerFind.setSelectionRange(end, end); } catch (e) { /* a search field may not take a selection */ }
    }
  }
  // how: 'back' (Back closed it), 'open' (a window opens from it: its step in the history becomes the window's), 'drag' (an app was dragged out), 'quick'
  // (at once, an app was put somewhere), else the person closed it (it slides down). The focus goes back to where it was, but after a drag or an open.
  function closeDrawer(how) {
    if (!drawerOpen()) { return; }
    cancelDrawerPress();
    pull = null;
    if (drawerButton) { drawerButton.setAttribute('aria-expanded', 'false'); }
    try {
      if (history.state && history.state.osDrawer && how !== 'back') {
        if (how === 'open') { history.replaceState({ os: 1 }, '', location.href); } else { drawerPop = true; history.back(); }
      }
    } catch (e) { drawerPop = false; }
    var timer = null;
    var onEnd = function (e) { if (e.target === drawerSheet) { done(); } };
    function done(keep) {
      clearTimeout(timer);
      drawerSheet.removeEventListener('animationend', onEnd);
      drawerClosing = null;
      drawer.classList.remove('is-closing');
      drawerSheet.classList.remove('is-settling');
      drawerSheet.style.transform = '';
      if (!keep) { drawer.hidden = true; }
    }
    if (reduced || how === 'open' || how === 'drag' || how === 'quick') {
      done();
    } else {
      drawerClosing = done;
      drawer.classList.add('is-closing');
      drawerSheet.addEventListener('animationend', onEnd);
      timer = setTimeout(done, 450);
    }
    if (how !== 'open' && how !== 'drag' && drawerFrom && body.contains(drawerFrom) && drawerFrom.getClientRects().length) {
      try { drawerFrom.focus({ preventScroll: true }); } catch (e) { /* no focus */ }
    }
  }

  // Add to home screen: at the end of the page that is seen (out of a folder that is off the screen), then shown there.
  function addFromDrawer(el) {
    closeDrawer('quick');
    var panel = el.closest('[data-folder-key]');
    restore(el);
    if (panel) { paintFolder(panel); }
    goToPage(pages().indexOf(el.parentNode), true);
    try { el.focus({ preventScroll: true }); } catch (e) { /* not focusable */ }
  }
  // Show on the home screen: its page (or its folder, open), and it nods.
  function showFromDrawer(el) {
    closeDrawer('quick');
    var panel = el.closest('[data-folder-key]');
    if (panel && tileOf(panel)) {
      goToPage(pages().indexOf(tileOf(panel).parentNode), false);
      openFolder(tileOf(panel));
    } else {
      goToPage(pages().indexOf(el.parentNode), true);
    }
    try { el.focus({ preventScroll: true }); } catch (e) { /* not focusable */ }
    var pic = $('.os-app__icon', el);
    if (!reduced && pic && pic.animate) { pic.animate([{ transform: 'none' }, { transform: 'scale(1.18)' }, { transform: 'none' }], { duration: 520, delay: 200, easing: 'cubic-bezier(.3, 1.35, .5, 1)' }); }
  }

  // The menu of an app in the drawer: where it goes (the home screen, the dock), then what every app has (open it here or in a tab, its details).
  function openDrawerMenu(entry, x, y) {
    var key = keyOf(entry);
    var el = thingOf(key);
    var where = placeOf(el);
    var kept = inDock(key);
    var pic = $('.os-app__icon > .mv-appicon, .os-app__icon > .os-ico', entry);
    var sub = where === 'page' ? 'On the home screen' : where === 'folder' ? 'In a folder' : kept ? 'In the Dock' : 'Not on the home screen';
    var menu = newMenu(titleOf(entry), pic, sub);
    // its windows first (the drawer goes, so the window is seen)
    var open = windowsOfIcon(entry);
    if (open.length) { windowEntries(menu, open, function () { closeDrawer('quick'); }); }
    if (el && where === 'off') { menu.appendChild(item('plus', 'Add to home screen', { run: function () { addFromDrawer(el); } })); }
    if (el && where !== 'off') { menu.appendChild(item('home', 'Show on the home screen', { run: function () { showFromDrawer(el); } })); }
    // MatOS itself: it opens its panel, and stays in the dock
    if (fixed(entry)) {
      sep(menu);
      menu.appendChild(item('monitor', 'Open', { run: function () { closeDrawer('quick'); openCenter(); } }));
      showMenu(menu, x, y);
      return;
    }
    if (dockableKey(entry)) {
      menu.appendChild(item(null, 'Keep in Dock', {
        check: kept,
        run: function () { closeDrawer('quick'); if (kept) { removeFromDock(dockEntry(key, dockKept)); } else { keepInDock(key); } }
      }));
    }
    sep(menu);
    appEntries(menu, entry, open.length > 0);
    showMenu(menu, x, y);
  }

  // An app dragged out of the drawer: the drawer goes, and the app's own thing follows the pointer over the page that is seen, as any thing that is dragged
  // (onto another app it makes a folder, onto the dock it is kept there and stays where it was). Let go nowhere (Escape): back where it was.
  function startDrawerDrag(e) {
    var key = keyOf(drawerDrag.entry);
    var id = drawerDrag.id;
    drawerDrag = null;
    var el = thingOf(key);
    var page = pages()[currentPage()] || pages()[0];
    if (!el || !page) { return; }
    e.preventDefault();
    var origin = { parent: el.parentNode, next: el.nextSibling };
    var panel = el.closest('[data-folder-key]');
    var wasDefault = asItComes();
    closeDrawer('drag');
    closeMenus();
    // the app is put on the desktop: the windows step aside for it
    if (active()) { showDesktop(); }
    if (!el.closest('.os-page')) {
      mine();
      page.appendChild(el);
      if (editing) { editHandles(el); }
      if (panel) { paintFolder(panel); }
      flow();
    }
    drag = { el: el, id: id, x0: e.clientX, y0: e.clientY, started: false, where: 'page' };
    startDrag(e);
    var r = el.getBoundingClientRect();
    drag.dx = Math.min(r.width / 2, 44);
    drag.dy = Math.min(r.height / 2, 44);
    drag.origin = origin;
    drag.panel = panel;
    drag.wasDefault = wasDefault;
    moveDrag(e.clientX, e.clientY);
  }
  function cancelDrawerPress() { if (drawerDrag) { clearTimeout(drawerDrag.timer); drawerDrag = null; } }

  if (drawer && drawerGrid && drawerSheet) {
    // a reload while it was open: its step in the history is the home screen's
    try { if (history.state && history.state.osDrawer) { history.replaceState({ os: 1 }, '', location.href); } } catch (e) { /* no history */ }

    drawer.addEventListener('click', function (e) {
      var t = e.target;
      if (t.closest('[data-os-drawer-close]')) { closeDrawer(); return; }
      // beside the apps: the veil above the sheet, the sheet around the grid, the empty part of the grid below its last row (not the gaps between the apps)
      var shown = drawerItems();
      var last = shown[shown.length - 1];
      var below = t === drawerGrid && (!last || e.clientY > last.getBoundingClientRect().bottom + 8);
      if (t === drawer || t === drawerSheet || below) { closeDrawer(); }
    });
    if (drawerFind) {
      drawerFind.addEventListener('input', filterDrawer);
    }

    // The keys: the arrows move in the grid (a row up from the first leads to the search, down from the search into the grid), Enter in the search opens the
    // first app, Tab and Shift+Tab stay in the drawer (the search, Close, the app of the grid that has the Tab, the foot of the Start menu).
    drawer.addEventListener('keydown', function (e) {
      var t = e.target;
      if (e.key === 'Tab') {
        var stops = [drawerFind, $('[data-os-drawer-close]', drawer), $('[tabindex="0"]', drawerGrid)].concat($$('.os-drawer__foot button', drawer)).filter(function (s) { return s && !s.hidden && s.getClientRects().length; });
        var at = stops.indexOf(document.activeElement);
        if (at === -1 || (e.shiftKey && at === 0) || (!e.shiftKey && at === stops.length - 1)) {
          e.preventDefault();
          stops[e.shiftKey ? (at <= 0 ? stops.length - 1 : at - 1) : (at === -1 || at === stops.length - 1 ? 0 : at + 1)].focus();
        }
        return;
      }
      if (t === drawerFind) {
        var shown = drawerItems();
        if (e.key === 'ArrowDown' && shown[0]) { e.preventDefault(); rove(shown[0]); shown[0].focus(); }
        if (e.key === 'Enter' && shown[0]) { e.preventDefault(); shown[0].click(); }
        return;
      }
      var entry = t.closest ? t.closest(drawerEntry) : null;
      if (!entry || e.ctrlKey || e.metaKey || e.altKey) { return; }
      var list = drawerItems();
      var i = list.indexOf(entry);
      var cols = Math.max(1, getComputedStyle(drawerGrid).gridTemplateColumns.split(' ').length);
      var next = { ArrowRight: i + 1, ArrowLeft: i - 1, ArrowDown: i + cols, ArrowUp: i - cols, Home: 0, End: list.length - 1 }[e.key];
      if (next === undefined) { return; }
      e.preventDefault();
      if (e.key === 'ArrowUp' && next < 0 && drawerFind) { drawerFind.focus(); return; }
      if (e.key === 'ArrowDown' && next >= list.length && Math.floor(i / cols) < Math.floor((list.length - 1) / cols)) { next = list.length - 1; }
      var to = list[next];
      if (to) { rove(to); to.focus(); }
    });
    drawer.addEventListener('focusin', function (e) {
      var entry = e.target.closest ? e.target.closest(drawerEntry) : null;
      if (entry && entry.getAttribute('tabindex') !== '0') { rove(entry); }
    });

    // A press on an app: the mouse drags it at once when it moves; a finger first holds it (its menu opens, as on a phone) and then drags it.
    drawer.addEventListener('pointerdown', function (e) {
      var entry = e.target.closest ? e.target.closest(drawerEntry) : null;
      if (!entry || drag || (e.pointerType === 'mouse' && e.button !== 0)) { return; }
      cancelDrawerPress();
      drawerDrag = { entry: entry, id: e.pointerId, x0: e.clientX, y0: e.clientY, armed: e.pointerType === 'mouse', timer: null };
      if (e.pointerType !== 'mouse') {
        drawerDrag.timer = setTimeout(function () {
          if (!drawerDrag) { return; }
          drawerDrag.armed = true;
          suppressClick = true;
          var r = entry.getBoundingClientRect();
          openDrawerMenu(entry, r.left, r.bottom + 8);
        }, 450);
      }
    });
    document.addEventListener('pointermove', function (e) {
      if (!drawerDrag || e.pointerId !== drawerDrag.id || drag) { return; }
      var moved = Math.abs(e.clientX - drawerDrag.x0) + Math.abs(e.clientY - drawerDrag.y0);
      // a finger that moves before it held the app scrolls the grid
      if (!drawerDrag.armed) { if (moved > 10) { cancelDrawerPress(); } return; }
      if (moved < 8) { return; }
      startDrawerDrag(e);
    }, { passive: false });
    document.addEventListener('pointerup', function (e) { if (drawerDrag && e.pointerId === drawerDrag.id) { cancelDrawerPress(); } });
    document.addEventListener('pointercancel', function (e) { if (drawerDrag && e.pointerId === drawerDrag.id) { cancelDrawerPress(); } });

    // A finger that holds an app does not scroll the grid while it drags it; a swipe down from the top of the grid (or the head) pulls the sheet down and closes it.
    drawerSheet.addEventListener('touchstart', function (e) {
      var t = e.touches[0];
      var inGrid = e.target.closest && e.target.closest('[data-os-drawer-grid]');
      pull = e.touches.length === 1 && !(e.target.closest && e.target.closest('input')) ? { x: t.clientX, y: t.clientY, top: !inGrid || drawerGrid.scrollTop <= 0, dy: 0 } : null;
    }, { passive: true });
    drawerSheet.addEventListener('touchmove', function (e) {
      if (drawerDrag && drawerDrag.armed) { if (e.cancelable) { e.preventDefault(); } return; }
      if (!pull || !pull.top || drag) { return; }
      var t = e.touches[0];
      var dy = t.clientY - pull.y;
      if (dy <= 0 || Math.abs(t.clientX - pull.x) > dy) { if (pull.dy === 0) { pull = null; } return; }
      if (e.cancelable) { e.preventDefault(); }
      pull.dy = dy;
      drawerSheet.classList.remove('is-settling');
      drawerSheet.style.transform = 'translateY(' + Math.round(dy) + 'px)';
    }, { passive: false });
    drawerSheet.addEventListener('touchend', function () {
      var p = pull;
      pull = null;
      if (!p || !p.dy) { return; }
      if (p.dy > 90) { closeDrawer(); return; }
      drawerSheet.classList.add('is-settling');
      drawerSheet.style.transform = '';
    });

    // The button in the dock opens it.
    document.addEventListener('click', function (e) {
      var b = e.target.closest ? e.target.closest('[data-os-drawer-open]') : null;
      if (b && shape().start && drawerOpen()) { closeDrawer(); return; }
      if (b) { openDrawer({ touch: e.pointerType === 'touch' }); return; }
      // Modern: the taskbar is free beside the Start menu; a click on its empty part closes it (an app, a window, a menu and the bell do so themselves)
      if (shape().start && drawerOpen() && e.target.closest && e.target.closest('.os-dock, .os-status') && !e.target.closest('button, a')) { closeDrawer(); }
    });

    // A swipe up on the home screen opens it (a finger on the pages or at the bottom, nothing being edited, no window in front).
    var swipe = null;
    document.addEventListener('touchstart', function (e) {
      var t = e.target;
      swipe = e.touches.length === 1 && !editing && !drag && !drawerOpen() && !active() && t.closest && t.closest('.os-pages, .os-bottom') && !t.closest('input, .os-menu, .os-editbar')
        ? { x: e.touches[0].clientX, y: e.touches[0].clientY, at: Date.now() } : null;
    }, { passive: true });
    document.addEventListener('touchend', function (e) {
      var s = swipe;
      swipe = null;
      if (!s || drag || editing) { return; }
      var p = e.changedTouches[0];
      var dx = p.clientX - s.x;
      var dy = p.clientY - s.y;
      if (dy < -70 && Math.abs(dy) > Math.abs(dx) * 1.5 && Date.now() - s.at < 900) { openDrawer({ touch: true }); }
    }, { passive: true });
  }

  // The search above the dock is the way into the drawer: what is typed there opens it and goes on in its search. The key / puts the focus there (in the
  // drawer: on its search).
  var find = $('[data-os-search]');
  if (find) {
    find.addEventListener('input', function () {
      var q = find.value;
      if (q.trim() === '') { return; }
      find.value = '';
      if (editing) { setEditing(false); }
      openDrawer({ query: q });
    });
    find.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') { find.value = ''; find.blur(); }
      if (e.key === 'Enter' || e.key === 'ArrowUp') { e.preventDefault(); openDrawer({}); }
    });
  }
  document.addEventListener('keydown', function (e) {
    if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey || e.defaultPrevented) { return; }
    var t = e.target;
    if (t && (t.isContentEditable || /^(input|textarea|select)$/i.test(t.tagName))) { return; }
    var to = drawerOpen() ? drawerFind : find;
    // (Retro has no search on the desktop: the one of All apps)
    if (!drawerOpen() && barBelow() && drawer && pagesEl) { e.preventDefault(); openDrawer({}); return; }
    if (!to || !to.getClientRects().length) { return; }
    e.preventDefault();
    to.focus();
  });

  // ------------------------------------------------------------------ the panel MatOS (the app MatOS: everything of the status bar where there is none)

  // A phone has no status bar (it shows its own clock): the app MatOS (the planet, data-os-center) opens this panel instead, a sheet of glass like the drawer.
  // It has the person, the notifications, what runs, the theme, then the entries of the menu of MatOS, of the settings and of the account: copied from those
  // menus each time it opens, so they are written in one place (_Launcher) and work the same (data-window, data-os-do, About, sign out). Escape, the button,
  // a click beside the sheet and Back close it; an entry that opens something closes it first.
  var center = document.getElementById('os-center');
  var centerSheet = center ? $('[data-os-center-sheet]', center) : null;
  var centerList = center ? $('[data-os-center-list]', center) : null;
  var centerFrom = null;
  var centerPop = false;
  function centerOpen() { return !!center && !center.hidden; }
  function copyEntries(menu, skip) {
    var out = [];
    if (!menu) { return out; }
    Array.prototype.slice.call(menu.children).forEach(function (n) {
      // (the theme of the person's menu: the panel has its own control)
      // (Programs belongs to the Start button of a taskbar: on a phone the dock has All apps)
      if (n.matches('.os-menu__head, .os-menu__foot, .os-menu__theme, [data-os-when="taskbar"]') || (skip && skip(n))) { return; }
      var sub = n.matches('[data-os-sub]') ? document.getElementById(n.getAttribute('data-os-sub')) : null;
      if (sub) {
        var head = document.createElement('div');
        head.className = 'os-menu__label';
        head.textContent = (n.querySelector('.os-menu__text') || n).textContent.trim();
        out.push(head);
        out = out.concat(copyEntries(sub));
        return;
      }
      var c = n.cloneNode(true);
      [c].concat($$('[role], [id]', c)).forEach(function (x) { x.removeAttribute('role'); x.removeAttribute('id'); });
      out.push(c);
    });
    return out;
  }
  function paintCenter() {
    if (!centerList) { return; }
    centerList.innerHTML = '';
    var brand = copyEntries(document.getElementById('os-brand-menu'));
    // the account's entries, without its second Sign out (the menu of MatOS has one)
    var account = copyEntries(document.getElementById('os-user-menu'), function (n) { return n.tagName === 'FORM'; });
    var heading = document.createElement('div');
    heading.className = 'os-menu__label';
    heading.textContent = 'Account';
    brand.concat([heading], account).forEach(function (n) { centerList.appendChild(n); });
    prepareMenu(centerList);
  }
  function openCenter() {
    if (!center || centerOpen()) { return; }
    centerFrom = document.activeElement;
    closeMenus();
    closeDrawer('quick');
    closeFolders();
    closeGallery();
    paintCenter();
    center.hidden = false;
    $$('[data-os-center]').forEach(function (b) { b.setAttribute('aria-expanded', 'true'); });
    if (centerSheet) { centerSheet.scrollTop = 0; }
    try { if (!(history.state && history.state.osCenter)) { history.pushState({ os: 1, osCenter: 1 }, '', location.href); } } catch (e) { /* no history */ }
    var close = $('[data-os-center-close]', center);
    if (close) { close.focus({ preventScroll: true }); }
  }
  // how: 'back' (Back closed it), 'open' (a window opens from it: its step in the history becomes the window's), else the person closed it.
  function closeCenter(how) {
    if (!centerOpen()) { return; }
    try {
      if (history.state && history.state.osCenter && how !== 'back') {
        if (how === 'open') { history.replaceState({ os: 1 }, '', location.href); } else { centerPop = true; history.back(); }
      }
    } catch (e) { centerPop = false; }
    center.hidden = true;
    $$('[data-os-center]').forEach(function (b) { b.setAttribute('aria-expanded', 'false'); });
    if (how !== 'open' && centerFrom && centerFrom.focus && document.contains(centerFrom)) { centerFrom.focus({ preventScroll: true }); }
    centerFrom = null;
  }
  if (center) {
    // Before the handlers of the document: what opens a window takes the panel's step in the history; the rest closes it and then does what it does.
    center.addEventListener('click', function (e) {
      var t = e.target;
      if (t === center || (t.closest && t.closest('[data-os-center-close]'))) { closeCenter(); return; }
      if (!t.closest || t.closest('[data-theme-set]')) { return; }
      if (t.closest('[data-window]')) { closeCenter('open'); return; }
      if (t.closest('[data-os-do], [data-os-about], button[type="submit"]')) { closeCenter(); }
    });
    center.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closeCenter(); return; }
      if (e.key !== 'Tab' || !centerSheet) { return; }
      // the focus stays in the panel
      var f = $$('a[href], button:not([disabled])', centerSheet).filter(function (x) { return !x.hidden && x.offsetParent !== null; });
      if (!f.length) { return; }
      if (e.shiftKey && document.activeElement === f[0]) { e.preventDefault(); f[f.length - 1].focus(); } else if (!e.shiftKey && document.activeElement === f[f.length - 1]) { e.preventDefault(); f[0].focus(); }
    });
  }
  document.addEventListener('click', function (e) {
    var b = e.target.closest ? e.target.closest('[data-os-center]') : null;
    if (!b || editing) { return; }
    e.preventDefault();
    if (centerOpen()) { closeCenter(); } else { openCenter(); }
  });

  // ------------------------------------------------------------------ the clocks and the greeting

  var formats = {
    time: { hour: '2-digit', minute: '2-digit' },
    date: { day: 'numeric', month: 'long', year: 'numeric' },
    'short-date': { weekday: 'short', day: 'numeric', month: 'short' },
    weekday: { weekday: 'long' },
  };
  function tick() {
    var now = new Date();
    $$('[data-os-clock]').forEach(function (el) {
      var f = formats[el.getAttribute('data-os-clock')];
      if (!f) { return; }
      el.textContent = f.hour ? now.toLocaleTimeString([], f) : now.toLocaleDateString([], f);
    });
    // The greeting is looked up each time: a refresh of the home screen draws the widget anew.
    var h = now.getHours();
    var part = h < 5 ? 'Good night' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening';
    $$('[data-os-greeting]').forEach(function (greet) { greet.textContent = part + ', ' + greet.getAttribute('data-os-greeting'); });
  }
  tick();
  setInterval(tick, 10000);

  // ------------------------------------------------------------------ the menus of the window in front, in the status bar (like the menu bar of a Mac)

  // MatDesign docs/PLATFORM.md "The menus of the window in front": a page in a window declares its menus (<template data-app-menu>, the tag helper app-menu, MatUi).
  // When its frame has loaded a page, the home screen forgets the menus of the page before and says hello (mat-shell-hello) to the origin it opened there; the page
  // answers with its menus (mat-app-menu), taken only from the frame of that window and from that origin, and cleaned by the rules below (the same as
  // Core/Integrations/AppMenus, a test holds the numbers together). While that window is in front they stand in the status bar beside the logo, the first one in bold
  // (the app's own); the desktop in front has none. An item opens a path of the app in its window or sends its command back into the frame (mat-app-command).
  // On a phone there is no room in the status bar: a menu button in the bar of the window opens all of them as one list.
  var MAX_MENUS = 8, MAX_ITEMS = 40, MAX_SUB = 20, MAX_MENU_LABEL = 40, MAX_ITEM_LABEL = 60, MAX_SHORTCUT = 20, MAX_HREF = 512;
  var MENU_COMMAND = /^[A-Za-z0-9._:-]{1,64}$/;
  var barEl = null;
  var barOpen = null;
  var barSeq = 0;

  // The origin a window opened: this MatOS for its own pages, else the address the window was given (the one Matcad serves for the app).
  function frameOrigin(w) {
    try { return new URL(w.url, location.href).origin; } catch (err) { return null; }
  }

  // The menus a frame sent, as the home screen draws them: labels as text, folded and cut; a link only a path of the frame's origin (resolved there, kept only
  // when it stays there: the path for this MatOS, the whole address for an app); a command only of MENU_COMMAND; one level of submenus; lines only between entries;
  // hidden entries and empty menus left out, the numbers limited. What is wrong is left out, never shown.
  function cleanMenus(menus, origin) {
    var text = function (v, max) {
      if (typeof v !== 'string') { return null; }
      var t = v.replace(/\s+/g, ' ').trim();
      return t ? t.slice(0, max).trim() : null;
    };
    var link = function (path) {
      if (typeof path !== 'string' || path.length > MAX_HREF || path.charAt(0) !== '/' || path.charAt(1) === '/' || /[\u0000-\u001F\u007F\\]/.test(path)) { return null; }
      var u;
      try { u = new URL(path, origin + '/'); } catch (err) { return null; }
      if (u.origin !== origin) { return null; }
      return origin === location.origin ? u.pathname + u.search + u.hash : u.href;
    };
    var items = function (list, max, deeper) {
      var out = [];
      (Array.isArray(list) ? list : []).forEach(function (it) {
        if (out.length >= max || !it || typeof it !== 'object' || it.hidden === true) { return; }
        if (it.separator === true) {
          if (out.length && !out[out.length - 1].separator) { out.push({ separator: true }); }
          return;
        }
        var label = text(it.label, MAX_ITEM_LABEL);
        if (!label) { return; }
        var clean = { label: label, disabled: it.disabled === true, checked: typeof it.checked === 'boolean' ? it.checked : null, shortcut: text(it.shortcut, MAX_SHORTCUT) };
        if (it.href !== undefined && it.href !== null) {
          clean.href = link(it.href);
          if (!clean.href) { return; }
        } else if (it.command !== undefined && it.command !== null) {
          if (typeof it.command !== 'string' || !MENU_COMMAND.test(it.command)) { return; }
          clean.command = it.command;
        } else if (Array.isArray(it.items) && deeper) {
          clean.items = items(it.items, MAX_SUB, false);
          clean.checked = null;
          clean.shortcut = null;
          if (!clean.items.length) { return; }
        } else { return; }
        out.push(clean);
      });
      while (out.length && out[out.length - 1].separator) { out.pop(); }
      return out;
    };
    var result = [];
    (Array.isArray(menus) ? menus : []).forEach(function (m) {
      if (result.length >= MAX_MENUS || !m || typeof m !== 'object') { return; }
      var label = text(m.label, MAX_MENU_LABEL);
      var list = label ? items(m.items, MAX_ITEMS, true) : [];
      if (list.length) { result.push({ label: label, items: list }); }
    });
    return result;
  }

  // A page loaded in the window: its menus are the old page's no more, and the new one is asked (to the origin the window opened: a page elsewhere never hears it).
  function askMenus(w) {
    w.menus = null;
    w.menuBtn = w.menuBtn || $('[data-win-menu]', w.el);
    if (w.menuBtn) { w.menuBtn.hidden = true; }
    if (w === active() || (barOpen && barOpen.w === w)) { renderBar(); }
    var origin = frameOrigin(w);
    try { if (origin && w.frame.contentWindow) { w.frame.contentWindow.postMessage({ type: 'mat-shell-hello', version: 1 }, origin); } } catch (err) { /* the frame went away */ }
  }

  window.addEventListener('message', function (e) {
    if (!e.data || typeof e.data !== 'object' || e.data.type !== 'mat-app-menu') { return; }
    var w = wins.filter(function (o) { return !o.leaving && o.frame.contentWindow === e.source && e.origin === frameOrigin(o); })[0];
    if (!w) { return; }
    w.menus = cleanMenus(e.data.menus, e.origin);
    w.menuOrigin = e.origin;
    w.menuBtn = w.menuBtn || $('[data-win-menu]', w.el);
    if (w.menuBtn) { w.menuBtn.hidden = !w.menus.length; }
    // (Retro: a window behind another one has its row of names too)
    if (w === active()) { renderBar(); } else if (barEl) { placeBar(active()); }
  });

  // What an item does: a link opens in the window, a command goes back into the frame (to the origin the menus came from); then the window has the focus.
  function choose(w, it) {
    if (!w || w.leaving || !it || it.disabled) { return; }
    closeMenus();
    if (it.href) { w.frame.setAttribute('src', it.href); setLoading(w, 'nav'); }
    else if (it.command && w.menuOrigin) {
      try { w.frame.contentWindow.postMessage({ type: 'mat-app-command', version: 1, command: it.command }, w.menuOrigin); } catch (err) { /* the frame went away */ }
    }
    try { w.frame.focus({ preventScroll: true }); } catch (err) { /* no focus */ }
  }

  // The entries of one menu (into a menu of the home screen): a check item says so (aria-checked, the tick of .os-menu__item), a disabled one is aria-disabled
  // (it keeps the focus moving through the menu), a shortcut stands at the right, a submenu opens beside its entry like Settings in the menu of MatOS.
  function fillMenu(menu, w, list) {
    list.forEach(function (it) {
      if (it.separator) { sep(menu); return; }
      var b;
      if (it.items) {
        var sub = newMenu(null);
        sub.id = 'os-bar-sub-' + (++barSeq);
        sub.classList.add('os-menu--sub');
        sub.setAttribute('aria-label', it.label);
        sub.setAttribute('data-os-parent', menu.id);
        sub.setAttribute('data-os-barsub', '');
        sub.hidden = true;
        fillMenu(sub, w, it.items);
        body.appendChild(sub);
        b = item(null, it.label, { 'data-os-sub': sub.id, 'aria-haspopup': 'menu', 'aria-expanded': 'false' });
        b.lastChild.className = 'os-menu__text';
        var more = document.createElement('span');
        more.className = 'os-menu__more';
        more.innerHTML = icon('chevron-right');
        b.appendChild(more);
      } else {
        b = item(null, it.label, { check: it.checked, run: it.disabled ? null : function () { choose(w, it); } });
        if (it.shortcut) {
          b.lastChild.className = 'os-menu__text';
          var key = document.createElement('kbd');
          key.className = 'os-menu__key';
          key.textContent = it.shortcut;
          b.appendChild(key);
        }
      }
      if (it.disabled) { b.setAttribute('aria-disabled', 'true'); }
      menu.appendChild(b);
    });
    var last = menu.lastElementChild;
    if (last && last.classList.contains('os-menu__sep')) { last.remove(); }
  }

  // Where the menus of the window in front are: in the status bar, or in the look Retro in the window itself, under its bar. There every window with menus keeps
  // the row while another one is in front (its names only, nothing jumps), and the row of the window in front is the real one (barEl).
  function placeBar(top) {
    var inWindow = barBelow();
    wins.forEach(function (w) {
      var show = inWindow && !w.leaving && w.menus && w.menus.length;
      if (!show) { if (w.menuRow) { w.menuRow.remove(); w.menuRow = null; } return; }
      if (!w.menuRow) {
        w.menuRow = document.createElement('div');
        w.menuRow.className = 'os-window__menus';
        w.el.insertBefore(w.menuRow, w.frame);
      }
      if (w === top) { if (barEl.parentNode !== w.menuRow) { w.menuRow.textContent = ''; w.menuRow.appendChild(barEl); } return; }
      var names = w.menus.map(function (m) { return m.label; });
      w.menuRow.textContent = '';
      names.forEach(function (n) { var s = document.createElement('span'); s.className = 'os-appmenu__btn'; s.setAttribute('aria-hidden', 'true'); s.textContent = n; w.menuRow.appendChild(s); });
    });
    if (!inWindow || !top || !top.menuRow) { if (barEl.parentNode !== activeName.parentNode) { activeName.parentNode.insertBefore(barEl, activeName.nextSibling); } }
  }

  // The menus in the status bar: after the logo, in place of the name of the window in front.
  function renderBar() {
    if (!statusBar || !activeName) { return; }
    if (!barEl) {
      barEl = document.createElement('nav');
      barEl.className = 'os-appmenu';
      barEl.setAttribute('data-os-appmenu', '');
      barEl.setAttribute('aria-label', 'Menus of the window');
      barEl.hidden = true;
      activeName.parentNode.insertBefore(barEl, activeName.nextSibling);
      barEl.addEventListener('click', function (e) {
        var b = e.target.closest ? e.target.closest('[data-os-bar]') : null;
        if (!b) { return; }
        e.stopPropagation();
        var i = parseInt(b.getAttribute('data-os-bar'), 10);
        if (barOpen && barOpen.index === i) { closeMenus(); } else { openBar(i, true); }
      });
      // the pointer moving to another menu while one is open opens that one, as on a Mac
      barEl.addEventListener('pointerover', function (e) {
        var b = e.target.closest ? e.target.closest('[data-os-bar]') : null;
        if (b && barOpen && barOpen.index !== parseInt(b.getAttribute('data-os-bar'), 10) && e.pointerType === 'mouse') { openBar(parseInt(b.getAttribute('data-os-bar'), 10), false); }
      });
      barEl.addEventListener('keydown', function (e) {
        var b = e.target.closest ? e.target.closest('[data-os-bar]') : null;
        if (!b) { return; }
        var all = $$('[data-os-bar]', barEl);
        var i = all.indexOf(b);
        if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
          e.preventDefault();
          e.stopPropagation();
          all[(i + (e.key === 'ArrowRight' ? 1 : all.length - 1)) % all.length].focus();
        } else if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          e.stopPropagation();
          openBar(i, true);
        }
      });
    }
    var top = active();
    var menus = top && top.menus && top.menus.length ? top.menus : null;
    placeBar(top);
    if (barOpen && (!menus || barOpen.w !== top)) { closeMenus(); }
    var open = barOpen ? barOpen.index : -1;
    var had = document.activeElement && barEl.contains(document.activeElement) ? $$('[data-os-bar]', barEl).indexOf(document.activeElement) : -1;
    barEl.innerHTML = '';
    barEl.hidden = !menus;
    activeName.hidden = !!menus;
    if (!menus) { return; }
    menus.forEach(function (m, i) {
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'os-appmenu__btn' + (i === 0 ? ' os-appmenu__btn--app' : '');
      b.setAttribute('data-os-bar', String(i));
      b.setAttribute('aria-haspopup', 'menu');
      b.setAttribute('aria-expanded', 'false');
      b.textContent = m.label;
      barEl.appendChild(b);
    });
    var buttons = $$('[data-os-bar]', barEl);
    if (had >= 0 && buttons[Math.min(had, buttons.length - 1)]) { buttons[Math.min(had, buttons.length - 1)].focus(); }
    // a menu that was open is drawn again in place (the page changed its menus: a Save that is offered now)
    if (open >= 0 && buttons[open]) { openBar(open, !!(document.activeElement && document.activeElement.closest && document.activeElement.closest('.os-menu'))); }
  }

  function openBar(i, focus) {
    var top = active();
    var buttons = $$('[data-os-bar]', barEl);
    if (!top || !top.menus || !top.menus[i] || !buttons[i]) { return; }
    closeMenus();
    var menu = newMenu(null);
    menu.id = 'os-bar-menu';
    menu.classList.add('os-menu--bar');
    menu.setAttribute('aria-label', top.menus[i].label);
    fillMenu(menu, top, top.menus[i].items);
    var r = buttons[i].getBoundingClientRect();
    body.appendChild(menu);
    appMenu = menu;
    menu.style.left = Math.max(8, Math.min(r.left, window.innerWidth - menu.offsetWidth - 8)) + 'px';
    // below its name; in a window low on the screen (Retro) above it, so it covers neither the names beside it nor the taskbar
    menu.style.top = (!barBelow() ? r.bottom + 4 : r.bottom + menu.offsetHeight <= area().bottom ? r.bottom : Math.max(0, r.top - menu.offsetHeight)) + 'px';
    buttons[i].setAttribute('aria-expanded', 'true');
    barOpen = { w: top, index: i, btn: buttons[i] };
    if (focus) { var first = $('.os-menu__item', menu); if (first) { first.focus(); } }
  }

  // On a phone: the menu button of the window opens all of its menus as one list, each under its name (a submenu as its entries under its own name).
  function openWindowMenus(w, btn) {
    if (!w.menus || !w.menus.length) { return; }
    var menu = newMenu(null);
    menu.id = 'os-bar-menu';
    menu.classList.add('os-menu--bar', 'os-menu--window');
    menu.setAttribute('aria-label', w.title || 'Menu');
    w.menus.forEach(function (m) {
      sep(menu);
      heading(menu, m.label);
      var run = [];
      var flush = function () { fillMenu(menu, w, run); run = []; };
      m.items.forEach(function (it) {
        if (!it.items) { run.push(it); return; }
        flush();
        heading(menu, it.label);
        fillMenu(menu, w, it.items);
      });
      flush();
    });
    var r = btn.getBoundingClientRect();
    body.appendChild(menu);
    appMenu = menu;
    menu.style.left = Math.max(8, Math.min(r.right - menu.offsetWidth, window.innerWidth - menu.offsetWidth - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(r.bottom + 4, window.innerHeight - menu.offsetHeight - 8)) + 'px';
    btn.setAttribute('aria-expanded', 'true');
    barOpen = { w: w, index: -1, btn: btn };
    var first = $('.os-menu__item', menu);
    if (first) { first.focus(); }
  }

  // The keys inside a menu of the bar: left and right go to the menu beside it (not on the entry of a submenu or inside one: that is the submenu's), Escape
  // gives the focus back to the menu's name in the bar.
  document.addEventListener('keydown', function (e) {
    if (!barOpen) { return; }
    var t = e.target;
    var inBar = t && t.closest && t.closest('#os-bar-menu');
    if (e.key === 'Escape') {
      var back = barOpen.btn;
      if (!(t && t.closest && t.closest('.os-menu--sub'))) { e.stopPropagation(); closeMenus(); if (back && body.contains(back)) { back.focus(); } }
      return;
    }
    if (!inBar || barOpen.index < 0 || (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight')) { return; }
    if (t.closest('.os-menu--sub') || (e.key === 'ArrowRight' && t.hasAttribute('data-os-sub'))) { return; }
    var count = $$('[data-os-bar]', barEl).length;
    e.preventDefault();
    e.stopPropagation();
    openBar((barOpen.index + (e.key === 'ArrowRight' ? 1 : count - 1)) % count, true);
  }, true);

  // ------------------------------------------------------------------ Restart this computer… (the menu of MatOS, like Restart… in the menu of a Mac)

  // The window #os-restart (_Launcher, opened as About is, data-os-about): the question in the words of Settings, Updates (Core/Updates/HostRestart.cs);
  // Restart posts to /api/host/restart. Tasks that wait or run: they are named, and the focus goes to the new question (its heading is described by the words
  // and the list, so a screen reader reads it all once, with no live region besides) and the
  // button becomes Restart anyway, which sends back the tasks it showed (seen): a task that started since is asked about again. Started: the update screen
  // (js/update-screen.js) is told to look now, and it locks the home screen until the computer is back. One request at a time; an answer that comes after
  // the window was closed is dropped (round), so a closed question never comes back as an old one.
  (function () {
    var box = document.getElementById('os-restart');
    if (!box) { return; }
    var go = $('[data-os-restart-go]', box);
    var cancel = $('[data-os-restart-cancel]', box);
    var title = $('[data-os-restart-title]', box);
    var text = $('[data-os-restart-text]', box);
    var list = $('[data-os-restart-jobs]', box);
    var error = $('[data-os-restart-error]', box);
    var label = go.lastElementChild;
    var first = { title: title.textContent, text: text.textContent, go: label.textContent };
    var seen = null;      // the ids of the tasks the question named, once it named some
    var inflight = false; // a request runs (also after the window was closed): no second one
    var round = 0;        // the window's opening: an answer of an earlier one is dropped
    function busy(on) {
      inflight = on;
      if (on) { go.setAttribute('aria-disabled', 'true'); } else { go.removeAttribute('aria-disabled'); }
    }
    function reset() {
      round++;
      seen = null;
      title.textContent = first.title;
      text.textContent = first.text;
      list.textContent = '';
      list.hidden = true;
      error.hidden = true;
      go.hidden = false;
      label.textContent = first.go;
      busy(inflight);
    }
    function fail(message) {
      error.textContent = message;
      error.hidden = false;
      go.hidden = true;
      cancel.focus();
    }
    box.addEventListener('close', reset);
    go.addEventListener('click', function () {
      if (inflight) { return; }
      busy(true);
      var mine = round;
      var body = new URLSearchParams();
      if (seen !== null) { body.set('seen', seen); }
      fetch('/api/host/restart', { method: 'POST', credentials: 'same-origin', headers: { 'RequestVerificationToken': token(), 'Accept': 'application/json' }, body: body })
        .then(function (r) { if (!r.ok) { throw new Error(String(r.status)); } return r.json(); })
        .then(function (d) {
          busy(false);
          if (d.outcome === 'started') {
            if (box.open) { box.close(); }
            window.postMessage({ type: 'mv-update-check' }, location.origin);
            return;
          }
          if (mine !== round || !box.open) { return; }
          if (d.outcome === 'ask') {
            seen = d.seen;
            var one = d.jobs.length === 1;
            title.textContent = 'Restart anyway?';
            list.hidden = false;
            list.textContent = '';
            d.jobs.forEach(function (j) { var li = document.createElement('li'); li.textContent = j; list.appendChild(li); });
            label.textContent = 'Restart anyway';
            text.textContent = (one ? 'A task waits or runs' : d.jobs.length + ' tasks wait or run') + '. A restart stops ' + (one ? 'it; it counts' : 'them; they count') + ' as interrupted.';
            title.focus();
            return;
          }
          fail(d.message);
        })
        .catch(function () {
          busy(false);
          if (mine !== round || !box.open) { return; }
          error.textContent = 'MatOS did not answer. Try again in a moment.';
          error.hidden = false;
        });
    });
  })();

  // ------------------------------------------------------------------ the bell: the number of unread notifications

  // The notification center is js/os-notify.js (the panel of the bell, the number on the bell and on the app MatOS, every 30 seconds): a page that loaded in a
  // window may have read or cleared notifications, so the bell looks again.
  function bell() { if (window.MatOSNotify) { window.MatOSNotify.bell(); } }

  // The small icons of the folders, an empty dock; the windows of before a reload, then an address with a window in it (last: everything above is ready).
  paintFolders();
  markDock();
  restoreWindows();
  fromAddress();
  addressRead = true;
  // an address that opened nothing (not a page of this MatOS) is dropped now
  if (!active()) { address(null, false); }
  // The end of the first start (/?start=1): the list "Getting started" in a window, only on an administrator's home screen (the page is theirs). The query
  // goes for everyone, so a reload or a refresh does not open it again.
  if (/(?:^\?|&)start=1(?:&|$)/.test(location.search)) {
    history.replaceState(history.state, '', location.pathname + location.hash);
    if (pagesEl && pagesEl.hasAttribute('data-os-admin')) { open('/Start', { title: 'Getting started' }); }
  }
  if (pagesEl && parseInt(pagesEl.getAttribute('data-autorefresh'), 10) > 0) { refreshIn(parseInt(pagesEl.getAttribute('data-autorefresh'), 10)); }
})();
