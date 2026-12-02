/* The App Builder (Pages/Builder; docs/ARCHITECTURE.md "The conversation"). Loaded by the conversation (Builder/App) and the form of a new app (Builder/New).
   - New: Ctrl or Cmd+Enter sends the form.
   - The conversation is a scroll area of its own above the composer: it opens at the newest turn, follows what grows at its end while the person is there
     (the AI's words, the files it writes, a folded part opened, the keyboard of a phone), and offers Jump to latest when they read further up. In a short
     window the page itself scrolls (matos.css), so the scroller is looked up when it is needed.
   - Live: the card of the AI at work ([data-builder-live]) asks /api/builder/{id}/live about once a second: the step, its words as they come, the summary and
     the files of a version as they are written. The page is read again when the work starts (so the log of its job is there) and when it ends (so the new
     version or the answer appears), at the same place when the person had scrolled up. The log itself is matos.js's job viewer.
   - The composer: Enter sends (Shift+Enter is a new line; on a touch screen Enter is a new line and the button sends), Ctrl or Cmd+Enter sends everywhere;
     Build or Ask swaps the placeholder and the hint; the box grows with the text; the draft and its mode are kept for the tab until they are sent; the
     starters of an empty conversation fill it; the chip of the model becomes a menu of the models MatAi lists. */
(function () {
  'use strict';

  var doc = document;
  var media = function (q) { return !!(window.matchMedia && window.matchMedia(q).matches); };
  var store = {
    get: function (key) { try { var v = window.sessionStorage.getItem(key); return v ? JSON.parse(v) : null; } catch (e) { return null; } },
    set: function (key, value) { try { window.sessionStorage.setItem(key, JSON.stringify(value)); } catch (e) { /* full or off */ } },
    drop: function (key) { try { window.sessionStorage.removeItem(key); } catch (e) { /* off */ } }
  };

  // ------------------------------------------------------------------------------------------------ New: Ctrl or Cmd+Enter sends the form; the templates keep what was typed
  var newForm = doc.querySelector('form[data-builder-new]');
  if (newForm) {
    newForm.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && (e.ctrlKey || e.metaKey) && !e.isComposing) { e.preventDefault(); newForm.requestSubmit(); }
    });

    // The description comes before the templates, and a template is a page of its own: once the person wrote something of their own, another template asks
    // first (matui.js: data-confirm on a link), and the template already chosen (Blank included) only puts the caret back into the box.
    var desc = newForm.querySelector('[data-builder-description]');
    var tiles = Array.prototype.slice.call(newForm.querySelectorAll('[data-template]'));
    if (desc && tiles.length) {
      var plain = function (s) { return s.replace(/\r\n?/g, '\n').trim(); };
      var original = plain(desc.getAttribute('data-builder-description') || '');
      var guard = function () {
        var own = plain(desc.value).length > 0 && plain(desc.value) !== original;
        tiles.forEach(function (t) {
          if (own && !t.classList.contains('is-active')) {
            var name = t.getAttribute('data-template-name') || 'this template';
            t.setAttribute('data-confirm', t.getAttribute('data-template') === 'blank'
              ? 'Start from a blank page? What you wrote is cleared.'
              : 'Start from ' + name + '? What you wrote is replaced by its description.');
            t.setAttribute('data-confirm-ok', t.getAttribute('data-template') === 'blank' ? 'Clear it' : 'Use the template');
          } else {
            t.removeAttribute('data-confirm');
            t.removeAttribute('data-confirm-ok');
          }
        });
      };
      desc.addEventListener('input', guard);
      guard();
      tiles.forEach(function (t) {
        t.addEventListener('click', function (e) {
          if (!t.classList.contains('is-active')) { return; }
          e.preventDefault();
          desc.focus();
        });
      });
    }
  }

  var chat = doc.querySelector('[data-builder-chat]');
  if (!chat) { return; }

  var id = chat.getAttribute('data-builder-chat');
  var area = chat.querySelector('[data-builder-scroll]');
  var list = area.querySelector('.mv-chat__list');
  var jump = chat.querySelector('[data-builder-jump]');
  var jumpText = jump ? jump.querySelector('[data-jump-text]') : null;
  var live = chat.querySelector('[data-builder-live]');
  var form = doc.getElementById('composer');
  var input = form.querySelector('[data-builder-input]');
  var send = form.querySelector('[data-builder-send]');
  var hint = doc.getElementById('composer-hint');
  var hintText = hint ? hint.querySelector('[data-hint-text]') : null;
  var viewKey = 'matos.builder.view.' + id;
  var draftKey = 'matos.builder.draft.' + id;

  // ------------------------------------------------------------------------------------------------ 1. the scroller and following
  var stuck = true;      // the person is at the bottom: what grows there stays in view
  var gliding = false;   // a smooth scroll to the bottom is under way
  var streaming = false; // the AI's words come in now

  function scroller() {
    return getComputedStyle(area).overflowY === 'auto' || getComputedStyle(area).overflowY === 'scroll'
      ? area : (doc.querySelector('.mat-main') || doc.scrollingElement);
  }

  function gap(sc) { return sc.scrollHeight - sc.scrollTop - sc.clientHeight; }

  function updateJump() {
    if (!jump) { return; }
    var sc = scroller();
    var show = !stuck && sc.scrollHeight > sc.clientHeight + 8;
    if (jumpText) { jumpText.textContent = streaming ? 'New words below' : 'Jump to latest'; }
    jump.hidden = !show;
  }

  function toBottom(smooth) {
    var sc = scroller();
    if (smooth && !media('(prefers-reduced-motion: reduce)') && typeof sc.scrollTo === 'function') {
      gliding = true;
      sc.scrollTo({ top: sc.scrollHeight, behavior: 'smooth' });
      setTimeout(function () { if (gliding) { gliding = false; follow(); } }, 1200);
    } else {
      sc.scrollTop = sc.scrollHeight;
    }
    stuck = true;
    updateJump();
  }

  doc.addEventListener('scroll', function (e) {
    var sc = scroller();
    if (e.target !== sc && !(sc === doc.scrollingElement && e.target === doc)) { return; }
    var bottom = gap(sc) < 48;
    if (gliding && bottom) { gliding = false; }
    stuck = gliding || bottom;
    updateJump();
  }, { capture: true, passive: true });

  // The person moves the conversation themselves: a smooth scroll on its way down gives way.
  ['wheel', 'touchmove'].forEach(function (type) { area.addEventListener(type, function () { gliding = false; }, { passive: true }); });

  function follow() { if (stuck) { toBottom(false); } else { updateJump(); } }
  if (typeof ResizeObserver === 'function') {
    var watcher = new ResizeObserver(follow);
    watcher.observe(list);
    watcher.observe(area);
  }
  if (window.visualViewport) { window.visualViewport.addEventListener('resize', follow); }
  window.addEventListener('resize', follow);

  if (jump) {
    jump.addEventListener('click', function () { toBottom(true); stuck = true; updateJump(); });
  }

  // ------------------------------------------------------------------------------------------------ 3. the place after a reload, and the draft
  function saveView() {
    if (stuck) { store.drop(viewKey); return; }
    var sc = scroller();
    var top = sc === doc.scrollingElement ? 0 : sc.getBoundingClientRect().top;
    var items = list.querySelectorAll('[data-chat-key]');
    for (var i = 0; i < items.length; i++) {
      var r = items[i].getBoundingClientRect();
      if (r.bottom > top) { store.set(viewKey, { key: items[i].getAttribute('data-chat-key'), offset: r.top - top, at: Date.now() }); return; }
    }
    store.drop(viewKey);
  }

  function restoreView() {
    var view = store.get(viewKey);
    store.drop(viewKey);
    if (!view || !view.key || !(Date.now() - view.at < 30000)) { return false; }
    var el = list.querySelector('[data-chat-key="' + String(view.key).replace(/[^\w-]/g, '') + '"]');
    if (!el) { return false; }
    var sc = scroller();
    var top = sc === doc.scrollingElement ? 0 : sc.getBoundingClientRect().top;
    sc.scrollTop += (el.getBoundingClientRect().top - top) - (Number(view.offset) || 0);
    stuck = gap(sc) < 48;
    return true;
  }

  // #live is the address after a message was sent: the newest turn is in view anyway, and the browser must not jump to the top of the card.
  if (location.hash === '#live' && window.history && history.replaceState) { history.replaceState(history.state, '', location.pathname + location.search); }

  // Where the conversation opens: where the person was before the page was read again, else at a turn the address names, else at the newest.
  var placed = restoreView();
  if (!placed && location.hash && location.hash !== '#live') {
    var named = null;
    try { named = list.querySelector(location.hash); } catch (e) { named = null; }
    if (named) { named.scrollIntoView({ block: 'start' }); stuck = gap(scroller()) < 48; placed = true; }
  }
  if (!placed) { toBottom(false); }
  updateJump();
  // The browser may still jump to #live (the address after a message was sent) once the page has loaded: the newest turn stays in view.
  var moved = false;
  ['wheel', 'touchstart', 'keydown', 'mousedown'].forEach(function (type) { doc.addEventListener(type, function () { moved = true; }, { capture: true, passive: true, once: true }); });
  window.addEventListener('load', function () { if (!placed && !moved) { toBottom(false); } });

  // ------------------------------------------------------------------------------------------------ 4. the composer
  var radios = Array.prototype.slice.call(form.querySelectorAll('input[name="Mode"]'));
  var busy = !send;
  var fine = media('(pointer: fine)');

  function mode() { var on = radios.filter(function (r) { return r.checked; })[0]; return on ? on.value : 'build'; }

  function showMode() {
    var m = mode() === 'ask' ? 'ask' : 'build';
    var ph = input.getAttribute('data-ph-' + m);
    if (ph) { input.placeholder = ph; }
    if (hint && hintText && !busy) { hintText.textContent = hint.getAttribute('data-hint-' + m) || hintText.textContent; }
  }

  function setMode(m) { radios.forEach(function (r) { r.checked = r.value === m; }); showMode(); }

  var grows = !(window.CSS && CSS.supports && CSS.supports('field-sizing', 'content'));
  function grow() {
    if (!grows) { return; }
    input.style.height = 'auto';
    input.style.height = input.scrollHeight + 'px';
  }

  function caretToEnd() {
    input.focus({ preventScroll: true });
    var end = input.value.length;
    try { input.setSelectionRange(end, end); } catch (e) { /* not a text field */ }
  }

  var flashTimer = 0;
  function flashHint() {
    if (!hint) { return; }
    hint.classList.remove('mv-composer__hint--flash');
    void hint.offsetWidth;
    hint.classList.add('mv-composer__hint--flash');
    clearTimeout(flashTimer);
    flashTimer = setTimeout(function () { hint.classList.remove('mv-composer__hint--flash'); }, 1600);
  }

  input.addEventListener('keydown', function (e) {
    if (e.key !== 'Enter' || e.isComposing || e.keyCode === 229) { return; }
    var mod = e.ctrlKey || e.metaKey;
    if (e.shiftKey && !mod) { return; }  // a new line
    if (!mod && !fine) { return; }       // a touch screen: Enter is a new line, the button sends
    e.preventDefault();
    if (send) { form.requestSubmit(send); } else { flashHint(); }
  });

  // The draft: kept for the tab while the page is read again (the live view, a refresh), until it is sent.
  var draftTimer = 0;
  var sent = false; // the message went: nothing keeps it again
  // At once: before the page is read again (the live view), with whether the box had the caret and where, so the person goes on typing where they were.
  function keepDraft(withCaret) {
    clearTimeout(draftTimer);
    if (sent) { return; }
    if (input.value.trim().length === 0) { store.drop(draftKey); return; }
    var d = { text: input.value, mode: mode() };
    if (withCaret && doc.activeElement === input) { d.focus = true; d.caret = input.selectionEnd; }
    store.set(draftKey, d);
  }
  function saveDraft() {
    clearTimeout(draftTimer);
    draftTimer = setTimeout(function () { keepDraft(false); }, 300);
  }
  input.addEventListener('input', function () { grow(); saveDraft(); });
  radios.forEach(function (r) { r.addEventListener('change', function () { showMode(); saveDraft(); }); });

  form.addEventListener('submit', function (e) {
    var by = e.submitter;
    if (e.defaultPrevented || !by || !(by.hasAttribute('data-builder-send') || by.hasAttribute('data-builder-log'))) { return; }
    clearTimeout(draftTimer);
    sent = true;
    store.drop(draftKey);
    store.drop(viewKey);
  });

  var draft = store.get(draftKey);
  var refocus = false;
  if (draft && typeof draft.text === 'string' && input.value.length === 0) {
    input.value = draft.text;
    if (draft.mode === 'ask' || draft.mode === 'build') { setMode(draft.mode); }
    // The page was read again while the person typed: the caret goes back into the box (once; the draft is kept without the mark).
    if (draft.focus === true) {
      refocus = true;
      store.set(draftKey, { text: draft.text, mode: mode() });
    }
  }
  showMode();
  grow();
  if (refocus) {
    input.focus({ preventScroll: true });
    var at = typeof draft.caret === 'number' && draft.caret >= 0 && draft.caret <= input.value.length ? draft.caret : input.value.length;
    try { input.setSelectionRange(at, at); } catch (e) { /* not a text field */ }
  }

  // The starters of an empty conversation fill the box and choose its mode; they do not send.
  chat.addEventListener('click', function (e) {
    var starter = e.target.closest ? e.target.closest('[data-builder-starter]') : null;
    if (!starter) { return; }
    input.value = starter.getAttribute('data-text') || '';
    setMode(starter.getAttribute('data-builder-starter') === 'ask' ? 'ask' : 'build');
    grow();
    saveDraft();
    caretToEnd();
  });

  // A question about a file (?ask=) or a message the server turned down: the box is where the person continues.
  if (/[?&]ask=/.test(location.search) || form.querySelector('.mat-field.is-invalid')) { caretToEnd(); }

  // The model: a menu of the models MatAi lists, asked for once after the page has loaded (it may take a few seconds). Without it the chip is a link to Settings.
  var chip = form.querySelector('[data-builder-model]');
  var menu = doc.getElementById('builder-models');
  function item(tag, cls) { var el = doc.createElement(tag); el.className = cls; return el; }
  function useIcon(name, cls) {
    var ns = 'http://www.w3.org/2000/svg';
    var svg = doc.createElementNS(ns, 'svg');
    svg.setAttribute('class', 'mat-icon' + (cls ? ' ' + cls : ''));
    svg.setAttribute('aria-hidden', 'true');
    var use = doc.createElementNS(ns, 'use');
    use.setAttribute('href', '#mat-i-' + name);
    svg.appendChild(use);
    return svg;
  }
  function choice(label, value, checked) {
    var b = item('button', 'mat-menu__item');
    b.type = 'submit';
    b.setAttribute('form', 'builder-model');
    b.name = 'model';
    b.value = value;
    b.setAttribute('role', 'menuitemradio');
    b.setAttribute('aria-checked', checked ? 'true' : 'false');
    var text = doc.createElement('span');
    text.textContent = label;
    b.appendChild(text);
    b.appendChild(useIcon('check', 'mat-menu__check'));
    return b;
  }
  function fillModels(d) {
    var current = d && typeof d.current === 'string' && d.current.length > 0 ? d.current : null;
    var models = d && Array.isArray(d.models) ? d.models.filter(function (m) { return typeof m === 'string' && m.length > 0; }) : [];
    menu.textContent = '';
    menu.appendChild(choice('The model of the binding', '', current === null));
    models.forEach(function (m) { menu.appendChild(choice(m, m, m === current)); });
    if (current !== null && models.indexOf(current) < 0) { menu.appendChild(choice(current, current, true)); }
    menu.appendChild(item('div', 'mat-menu__sep')).setAttribute('role', 'separator');
    var more = item('a', 'mat-menu__item');
    more.href = chip.getAttribute('href');
    more.setAttribute('role', 'menuitem');
    more.appendChild(useIcon('sliders'));
    var moreText = doc.createElement('span');
    moreText.textContent = 'More in Settings';
    more.appendChild(moreText);
    menu.appendChild(more);
    // Now the chip opens the menu (matui.js: data-menu-toggle); before, it was the link to Settings.
    chip.setAttribute('data-menu-toggle', 'builder-models');
    chip.setAttribute('data-menu-place', 'top');
    chip.setAttribute('aria-haspopup', 'menu');
    chip.setAttribute('aria-expanded', 'false');
    chip.setAttribute('role', 'button');
    // A link that acts as a button answers Space too (a link alone only knows Enter).
    chip.addEventListener('keydown', function (e) {
      if (e.key !== ' ' && e.key !== 'Spacebar') { return; }
      e.preventDefault();
      chip.click();
    });
  }
  if (chip && menu) {
    setTimeout(function () {
      fetch(chip.getAttribute('data-builder-model'), { credentials: 'same-origin', cache: 'no-store', headers: { 'Accept': 'application/json' } })
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (d) { if (d) { fillModels(d); } })
        .catch(function () { /* the chip stays a link */ });
    }, 1000);
  }

  // ------------------------------------------------------------------------------------------------ 2. live
  if (!live) { return; }

  var url = live.getAttribute('data-builder-live');
  var started = live.getAttribute('data-builder-started') === 'true';
  var phase = live.querySelector('[data-live-phase]');
  var meta = live.querySelector('[data-live-meta]');
  var summary = live.querySelector('[data-live-summary]');
  var text = live.querySelector('[data-live-text]');
  var files = live.querySelector('[data-live-files]');
  var reloading = false;
  var lastReply = '';
  var lastFiles = '';
  var settle = 0;
  var grewAt = 0;

  function reload() {
    if (reloading) { return; }
    reloading = true;
    saveView();
    keepDraft(true); // what was typed in the last moment too (saveDraft waits a little), and the caret

    // The conversation again with a plain GET (a page that came from a form, ?handler=..., is never sent again); it opens at the newest turn, or where the person was.
    var u = new URL(location.href);
    u.searchParams.delete('handler');
    u.hash = '';
    location.replace(u.toString());
  }

  function words(d) {
    var parts = [];
    if (d.seconds >= 0) { parts.push(d.seconds < 60 ? d.seconds + ' s' : Math.floor(d.seconds / 60) + ' min ' + (d.seconds % 60) + ' s'); }
    if (d.chars > 0) { parts.push(d.chars < 2000 ? d.chars + ' characters' : Math.round(d.chars / 1000) + ' KB'); }
    if (d.files && d.files.length) { parts.push(d.files.length + (d.files.length === 1 ? ' file' : ' files')); }
    return parts.join(' · ');
  }

  function render(d) {
    phase.textContent = d.phase || 'Working';
    meta.textContent = words(d);

    summary.hidden = !d.summary;
    if (d.summary) { summary.textContent = d.summary; }

    if (d.reply !== lastReply) {
      if ((d.reply || '').length > lastReply.length) { grewAt = Date.now(); }
      lastReply = d.reply || '';
      text.hidden = lastReply.length === 0;
      text.textContent = lastReply;
    }
    // The caret blinks while the words come in (matos.css: .mv-live__text--streaming): they grew in the last few seconds.
    streaming = !!d.active && lastReply.length > 0 && Date.now() - grewAt < 3000;
    text.classList.toggle('mv-live__text--streaming', streaming);

    var list2 = (d.files || []).map(function (f) { return f.path + '|' + f.lines + '|' + f.done; }).join('\n');
    if (list2 !== lastFiles) {
      lastFiles = list2;
      files.hidden = !d.files || d.files.length === 0;
      files.textContent = '';
      (d.files || []).forEach(function (f) {
        var li = doc.createElement('li');
        li.className = 'mv-live__file' + (f.done ? '' : ' is-writing');
        var path = doc.createElement('span');
        path.className = 'mat-mono';
        path.textContent = f.path;
        var lines = doc.createElement('span');
        lines.className = 'mat-muted';
        lines.textContent = f.done ? f.lines + ' lines' : 'writing … ' + f.lines;
        li.appendChild(path);
        li.appendChild(lines);
        files.appendChild(li);
      });
    }
    follow();
  }

  function tick() {
    fetch(url, { credentials: 'same-origin', cache: 'no-store', headers: { 'Accept': 'application/json' } })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (d) {
        if (!d) { setTimeout(tick, 3000); return; }
        if (d.active) {
          if (!started) { reload(); return; }
          render(d);
          setTimeout(tick, 900);
        } else if (d.waiting && (!started || ++settle < 4)) {
          // Waiting for its turn; or just between two steps of the job: a moment before the page is read again.
          setTimeout(tick, 1500);
        } else {
          reload();
        }
      })
      .catch(function () { setTimeout(tick, 3000); });
  }

  tick();
})();
