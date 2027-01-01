/* MatOS: a page inside a window of the home screen. Loaded in the <head> of every page, before it is drawn.
   The home screen (Pages/Shared/_Launcher.cshtml, js/os.js) opens a page in a window of its own: an iframe of the same MatOS.
   In there a page drops the menu and the header of the shell (the window has a title, Back and Close); see .mv-in-window in matos.css.
   - A page that belongs to the whole tab (sign-in, a shared link: <html data-top-level>) leaves the window and takes the tab.
   - An error (<html data-window-error>) stays in the window: with the tab taken, the home screen would bring the window, and the error, back. Its way home closes it.
   - The home screen itself never draws inside the window: when a page lands on it (a redirect to /), the window closes instead.
   - A link to the home screen inside the window puts the window away (the page stays as it is).
   - A link with data-window asks the home screen for a window of its own (the message mv-open), beside this one.
   - A page that loads asks the home screen to look at the update screen now (the message mv-update-check, js/update-screen.js).
   - Tabs that do not fit show the current one and fade out where more of them wait.
   Outside a window (the classic view) an app is never framed beside the menu of MatOS: see classicApps. */
(function () {
  'use strict';

  var inWindow = false;
  try { inWindow = window.top !== window.self && window.top.location.origin === window.location.origin; } catch (e) { inWindow = false; }
  var html = document.documentElement;
  if (!inWindow) { classicApps(); return; }

  // The classic view, a page in a tab of its own. An app has its own menu, so a link to it opens the app in a new tab, and Pages/Apps/Open itself (that tab, or its
  // address typed or kept) gives its place to the app (<html data-app-address>): it is a page only for the windows of the home screen.
  function classicApps() {
    var address = html.getAttribute('data-app-address');
    if (address && /^https?:\/\//i.test(address)) {
      html.hidden = true;
      window.location.replace(address);
      return;
    }
    if (html.hasAttribute('data-os')) { return; } // the home screen opens its apps itself (js/os.js)
    // (the target is set before the browser follows the link, so its own ways stay: the keyboard, the middle button, Ctrl)
    document.addEventListener('click', function (e) {
      var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
      if (!a || a.target || a.origin !== window.location.origin || a.pathname.toLowerCase() !== '/apps/open') { return; }
      a.target = '_blank';
      a.rel = 'noopener';
    }, true);
  }

  // A path of this MatOS only, never another address (//host, /\host, and /<tab>/host: the address parser drops tabs and line breaks, so a control
  // character or a backslash is refused outright): resolved against this page and kept only on this origin, the resolved path. Null for anything else.
  function ownPath(path) {
    if (typeof path !== 'string' || path.charAt(0) !== '/' || /[\u0000-\u001F\u007F\\]/.test(path)) { return null; }
    var u;
    try { u = new URL(path, window.location.href); } catch (err) { return null; }
    return u.origin === window.location.origin ? u.pathname + u.search + u.hash : null;
  }

  var home = function (close) { window.top.postMessage({ type: 'mv-home', close: !!close }, window.location.origin); };

  if (html.hasAttribute('data-os')) { home(true); return; }
  if (html.hasAttribute('data-top-level')) { window.top.location.href = window.location.href; return; }

  html.classList.add('mv-in-window');

  // The page leaves for the next one (a link, a form, Back): the home screen shows a thin bar under the bar of the window until the next one has loaded
  // (js/os.js, "a window that loads"). Not for a download (a link with download, or one of the addresses that send a file), which leaves nothing to load.
  var downloading = false;
  document.addEventListener('click', function (e) {
    var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
    downloading = !!a && (a.hasAttribute('download') || /(?:[?&]handler=Download|\/download\b|\/api\/files\/download)/i.test(a.getAttribute('href') || ''));
  }, true);
  window.addEventListener('beforeunload', function () {
    if (downloading) { downloading = false; return; }
    try { window.top.postMessage({ type: 'mv-loading' }, location.origin); } catch (err) { /* the home screen went away */ }
  });
  // An app in Apps/Open (the frame #app-frame of another address): its Reload, and the moment it has loaded again.
  document.addEventListener('click', function (e) {
    if (e.target && e.target.closest && e.target.closest('[data-frame-reload]')) { window.top.postMessage({ type: 'mv-loading' }, location.origin); }
  });
  var watchApp = function () {
    var appFrame = document.querySelector('iframe[data-app-menu-relay]');
    if (appFrame) { appFrame.addEventListener('load', function () { window.top.postMessage({ type: 'mv-loading', on: false }, location.origin); }); }
  };
  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', watchApp); } else { watchApp(); }
  // An app whose address this device cannot reach leaves a white frame, and the browser says nothing about a frame of another origin. A request without CORS tells the two
  // apart: it fails only when nothing answers. Then the page says so (Apps/Open, data-app-unreachable).
  var reachApp = function () {
    var frame = document.querySelector('iframe[data-app-origin]');
    var note = document.querySelector('[data-app-unreachable]');
    if (!frame || !note || !/^https?:/.test(frame.getAttribute('data-app-origin'))) { return; }
    fetch(frame.getAttribute('data-app-origin') + '/', { mode: 'no-cors', cache: 'no-store', credentials: 'include' })
      .catch(function () { frame.hidden = true; note.hidden = false; });
    note.querySelector('[data-app-retry]').addEventListener('click', function () { location.reload(); });
  };
  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', reachApp); } else { reachApp(); }

  document.addEventListener('click', function (e) {
    var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
    if (!a || e.defaultPrevented || a.target === '_blank' || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) { return; }
    // A link that opens a window of its own (data-window, the list "Getting started"): the home screen opens it beside this one. A path of this MatOS only.
    var own = a.getAttribute('data-window');
    if (own !== null) {
      own = ownPath(own);
      if (own) {
        e.preventDefault();
        window.top.postMessage({ type: 'mv-open', url: own, title: a.getAttribute('data-title') || '' }, location.origin);
      }
      return;
    }
    var url = new URL(a.getAttribute('href'), window.location.href);
    if (url.origin === window.location.origin && url.pathname === '/' && !url.search) {
      e.preventDefault();
      home(html.hasAttribute('data-window-error'));
    }
  }, true);

  // Tabs wider than the window scroll sideways: the current one is brought into view (only the tabs scroll, not the page), and the side where more tabs
  // wait is marked (mv-more-start, mv-more-end), which fades out in matos.css. A window that is resized or a tray that is scrolled marks again.
  function mark(tabs) {
    var more = tabs.scrollWidth - tabs.clientWidth > 1;
    tabs.classList.toggle('mv-more-start', more && tabs.scrollLeft > 1);
    tabs.classList.toggle('mv-more-end', more && tabs.scrollLeft < tabs.scrollWidth - tabs.clientWidth - 1);
  }

  function tabs() {
    Array.prototype.forEach.call(document.querySelectorAll('.mat-tabs'), function (list) {
      var current = list.querySelector('.mat-tab.is-active, .mat-tab[aria-selected="true"]');
      if (current && list.scrollWidth > list.clientWidth) {
        var box = list.getBoundingClientRect();
        var tab = current.getBoundingClientRect();
        if (tab.right > box.right) { list.scrollLeft += tab.right - box.right + 24; }
        else if (tab.left < box.left) { list.scrollLeft -= box.left - tab.left + 24; }
      }
      mark(list);
      list.addEventListener('scroll', function () { mark(list); }, { passive: true });
    });
    window.addEventListener('resize', function () {
      Array.prototype.forEach.call(document.querySelectorAll('.mat-tabs'), mark);
    });
  }

  // The saved wallpaper of the account (the page Account, Home screen: data-os-wallpaper): the home screen behind takes it at once (the message mv-wallpaper),
  // it never reloads by itself.
  function wallpaper() {
    var el = document.querySelector('[data-os-wallpaper]');
    if (!el) { return; }
    window.top.postMessage({ type: 'mv-wallpaper', id: el.getAttribute('data-os-wallpaper'), dark: el.getAttribute('data-os-wallpaper-dark') === 'true' }, location.origin);
  }

  // The saved look of the account (the same page, data-os-look-saved): the home screen and every open window take it at once (the message mv-look).
  function look() {
    var el = document.querySelector('[data-os-look-saved]');
    if (!el) { return; }
    window.top.postMessage({ type: 'mv-look', id: el.getAttribute('data-os-look-saved') }, location.origin);
  }

  // The menus of the page in the status bar of the home screen (MatDesign docs/PLATFORM.md "The menus of the window in front"): the page declares them in
  // <template data-app-menu> (JSON, the tag helper app-menu). When the frame has loaded, the home screen says hello (mat-shell-hello); the page answers with its
  // menus (mat-app-menu), and a chosen command comes back (mat-app-command): the event mat:app-command on the template and a click on [data-app-command="<command>"].
  // data-app-command-when="changed" keeps that item disabled until its form has changed. Only with the home screen of this origin, its parent. A toolkit that does
  // this itself (MatUi.appMenu, a later matui.js) has the last word: then this part steps aside.
  var AM_COMMAND = /^[A-Za-z0-9._:-]{1,64}$/;
  var am = { ready: false, changed: [] };
  function amToolkit() { return !!(window.MatUi && window.MatUi.appMenu); }
  function amTemplate() { return document.querySelector('template[data-app-menu]'); }
  function amRead() {
    var t = amTemplate();
    if (!t) { return null; }
    try {
      var data = JSON.parse((t.content || t).textContent || '');
      return data && Array.isArray(data.menus) ? data.menus : [];
    } catch (err) { return []; }
  }
  function amTarget(command) { return AM_COMMAND.test(command) ? document.querySelector('[data-app-command="' + command + '"]') : null; }
  function amWaits(el) {
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') { return true; }
    return el.getAttribute('data-app-command-when') === 'changed' && am.changed.indexOf(el.form || el.closest('form')) < 0;
  }
  function amState(items) {
    return items.map(function (it) {
      if (!it || typeof it !== 'object') { return it; }
      var copy = {};
      Object.keys(it).forEach(function (k) { copy[k] = it[k]; });
      if (Array.isArray(it.items)) { copy.items = amState(it.items); }
      var el = typeof it.command === 'string' && it.disabled === undefined ? amTarget(it.command) : null;
      if (el) { copy.disabled = amWaits(el); }
      return copy;
    });
  }
  function amSend() {
    var menus = amRead();
    if (!am.ready || !menus || amToolkit()) { return; }
    window.parent.postMessage({ type: 'mat-app-menu', version: 1, menus: amState(menus) }, location.origin);
  }
  function amHas(items, command) {
    return items.some(function (it) { return it && !it.hidden && !it.disabled && (it.command === command || (Array.isArray(it.items) && amHas(it.items, command))); });
  }
  window.addEventListener('message', function (e) {
    if (e.source !== window.parent || e.origin !== location.origin || !e.data || typeof e.data !== 'object' || amToolkit()) { return; }
    if (e.data.type === 'mat-shell-hello') { am.ready = true; amSend(); return; }
    if (e.data.type !== 'mat-app-command' || !am.ready || typeof e.data.command !== 'string') { return; }
    var command = e.data.command;
    var menus = amRead();
    if (!menus || !AM_COMMAND.test(command) || !amHas(amState(menus), command)) { return; }
    amTemplate().dispatchEvent(new CustomEvent('mat:app-command', { bubbles: true, detail: { command: command } }));
    var el = amTarget(command);
    if (el && !amWaits(el)) { el.click(); }
  });
  // An installed app in the window (Pages/Apps/Open: the app in a frame of this page, iframe[data-app-menu-relay]): this page passes its menus on. When the app's
  // frame has loaded, it says hello to the origin it opened there (data-app-origin) and the home screen loses the menus of the page before; the app's answer comes
  // only from that frame and that origin, and goes to the home screen with every link turned into the window of the app at that path
  // (data-app-window + &path=, Core/Integrations/ShellRules.WindowOf), so the home screen opens it here; a chosen command goes back to the app, to that origin.
  // (the home screen says its hello only when this page has loaded, and that waits for the app's frame: the last menus of the app are kept and sent again then)
  var relay = { frame: null, origin: null, base: null, menus: [] };
  function relaySend() { window.parent.postMessage({ type: 'mat-app-menu', version: 1, menus: relay.menus }, location.origin); }
  function relayLink(href) {
    if (typeof href !== 'string' || href.charAt(0) !== '/' || href.charAt(1) === '/' || /[\u0000-\u001F\u007F\\]/.test(href)) { return null; }
    return relay.base + '&path=' + encodeURIComponent(href);
  }
  function relayItems(items) {
    return (Array.isArray(items) ? items : []).map(function (it) {
      if (!it || typeof it !== 'object') { return it; }
      var copy = {};
      Object.keys(it).forEach(function (k) { copy[k] = it[k]; });
      if (it.href !== undefined && it.href !== null) { copy.href = relayLink(it.href); if (!copy.href) { return null; } }
      if (Array.isArray(it.items)) { copy.items = relayItems(it.items); }
      return copy;
    }).filter(function (it) { return it !== null; });
  }
  function relayStart() {
    var f = document.querySelector('iframe[data-app-menu-relay]');
    var origin = f && f.getAttribute('data-app-origin');
    var base = f && f.getAttribute('data-app-window');
    if (!f || !origin || !base || !/^https?:\/\/[^/]+$/.test(origin) || ownPath(base) !== base) { return; }
    relay = { frame: f, origin: origin, base: base, menus: [] };
    var hello = function () { try { f.contentWindow.postMessage({ type: 'mat-shell-hello', version: 1 }, origin); } catch (err) { /* the frame went away */ } };
    f.addEventListener('load', function () { relay.menus = []; relaySend(); hello(); });
    hello();
  }
  window.addEventListener('message', function (e) {
    if (!relay.frame || !e.data || typeof e.data !== 'object') { return; }
    if (e.data.type === 'mat-app-menu' && e.source === relay.frame.contentWindow && e.origin === relay.origin) {
      var menus = (Array.isArray(e.data.menus) ? e.data.menus : []).map(function (m) {
        return m && typeof m === 'object' ? { label: m.label, items: relayItems(m.items) } : null;
      }).filter(function (m) { return m !== null; });
      relay.menus = menus;
      relaySend();
      return;
    }
    // the app leaves its page for the next one (MatUi says so, docs/PLATFORM.md of MatDesign): the bar under the bar of the window, until the frame has loaded
    if (e.data.type === 'mat-app-loading' && e.source === relay.frame.contentWindow && e.origin === relay.origin) {
      window.parent.postMessage({ type: 'mv-loading', on: e.data.on !== false, soft: true }, location.origin);
      return;
    }
    if (e.data.type === 'mat-shell-hello' && e.source === window.parent && e.origin === location.origin) { relaySend(); return; }
    if (e.data.type === 'mat-app-command' && e.source === window.parent && e.origin === location.origin && typeof e.data.command === 'string' && AM_COMMAND.test(e.data.command)) {
      try { relay.frame.contentWindow.postMessage({ type: 'mat-app-command', version: 1, command: e.data.command }, relay.origin); } catch (err) { /* the frame went away */ }
    }
  });

  function amChange(e) {
    var form = e.target && e.target.form;
    if (!form || am.changed.indexOf(form) >= 0 || !form.querySelector('[data-app-command-when="changed"]')) { return; }
    am.changed.push(form);
    amSend();
  }
  document.addEventListener('input', amChange, true);
  document.addEventListener('change', amChange, true);

  // A page that loads in a window (Update MatOS or Install updates was just clicked there) asks the home screen to look at the update screen now
  // (the message mv-update-check, js/update-screen.js), not at its next look.
  function updates() { window.top.postMessage({ type: 'mv-update-check' }, location.origin); }

  function ready() { tabs(); look(); wallpaper(); updates(); relayStart(); }
  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', ready); } else { ready(); }
})();
