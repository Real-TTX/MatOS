/* MatOS: the file manager (Pages/Files/Index.cshtml, css/files.css, docs/ARCHITECTURE.md "The file manager").
   Everything goes through /api/files (Infrastructure/FileEndpoints.cs), which goes through MatDock: MatOS never touches a file itself.
   - the volumes at the left: the toolkit's tree, a folder's folders load when it opens (mat:tree-load -> MatUi.tree.setChildren)
   - the folder: a list (the toolkit's table) or tiles (mat-gallery), sorted, searched below the folder, several chosen (click, Ctrl, Shift, the checks)
   - upload: dropped files and folders, or chosen ones, in parts of data-part bytes with progress; a name that is there is replaced only when asked
   - download (several or a folder as a zip), new folder, rename, copy and move (the dialog, Ctrl+C/X/V, or dragging onto a folder or a volume; Ctrl while
     dragging copies), delete (into the bin of a volume of MatOS, else for good after a question), the bin (put back, delete for good, empty)
   - a preview of pictures, texts, PDFs, videos and sounds, with the one before and the next one
   - the menu of a right click (also Shift+F10 and the menu key) and the keys of a file manager
   What may take long (between volumes, deleting a folder for good, emptying a bin) is a job: the page follows /api/jobs/{id}/log and reloads when it is done. */
(function () {
  'use strict';

  var fm = document.querySelector('[data-fm]');
  if (!fm) { return; }

  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var PART = parseInt(fm.getAttribute('data-part'), 10) || 16777216;
  var MAX = parseInt(fm.getAttribute('data-max'), 10) || 0;
  var lang = document.documentElement.lang || navigator.language || 'en';
  var touch = window.matchMedia('(pointer: coarse)');

  var el = {
    tree: $('#fm-tree'),
    crumbs: $('[data-fm-crumbs]', fm),
    list: $('[data-fm-list]', fm),
    drop: $('[data-fm-drop]', fm),
    empty: $('[data-fm-empty]', fm),
    emptyTitle: $('[data-fm-empty-title]', fm),
    emptyText: $('[data-fm-empty-text]', fm),
    status: $('[data-fm-status]', fm),
    search: $('[data-fm-search]', fm),
    sort: $('[data-fm-sort]', fm),
    dir: $('[data-fm-dir]', fm),
    bulk: $('[data-fm-bulk]', fm),
    count: $('[data-fm-count]', fm),
    warning: $('[data-fm-warning]', fm),
    warningText: $('[data-fm-warning-text]', fm),
    bin: $('[data-fm-bin]', fm),
    file: $('[data-fm-file]', fm),
    uploads: $('[data-fm-uploads]', fm),
    uploadList: $('[data-fm-uploadlist]', fm),
    menu: $('[data-fm-menu]', fm),
    folderMenu: $('[data-fm-menu-folder]', fm),
    preview: $('#fm-preview'),
    target: $('#fm-target')
  };

  var state = {
    volume: fm.getAttribute('data-volume') || '',
    path: fm.getAttribute('data-path') || '',
    root: null,          // the volume shown: {name, writable, hasBin, warning, ...}
    entries: [],         // what the list shows, in its order
    mode: 'folder',      // folder | search | bin
    query: '',
    view: read('matos.files.view') === 'grid' ? 'grid' : 'list',
    sort: read('matos.files.sort') || 'name',
    desc: read('matos.files.desc') === 'true',
    chosen: new Set(),   // paths (bin: ids)
    anchor: -1,          // where a Shift range starts
    focus: 0,            // the item with the tab stop
    clipboard: null,     // {volume, items: [paths], move}
    loading: 0
  };

  function read(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function write(key, value) { try { localStorage.setItem(key, value); } catch (e) { /* private mode */ } }

  // ------------------------------------------------------------------ words, numbers, icons

  function icon(name) {
    var svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('class', 'mat-icon');
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('focusable', 'false');
    var use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
    use.setAttribute('href', '#mat-i-' + name);
    svg.appendChild(use);
    return svg;
  }

  function node(tag, cls, text) {
    var n = document.createElement(tag);
    if (cls) { n.className = cls; }
    if (text !== undefined && text !== null) { n.textContent = text; }
    return n;
  }

  function size(bytes) {
    if (bytes < 1024) { return bytes + ' B'; }
    var units = ['KB', 'MB', 'GB', 'TB'];
    var v = bytes / 1024;
    var i = 0;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return v.toLocaleString(lang, { maximumFractionDigits: v < 10 ? 1 : 0 }) + ' ' + units[i];
  }

  function when(seconds) {
    if (!seconds) { return ''; }
    var d = new Date(seconds * 1000);
    var today = new Date();
    return d.toDateString() === today.toDateString()
      ? d.toLocaleTimeString(lang, { hour: '2-digit', minute: '2-digit' })
      : d.toLocaleDateString(lang, { year: 'numeric', month: 'short', day: 'numeric' });
  }

  function iconOf(entry) {
    if (entry.folder) { return 'folder'; }
    switch (entry.preview) {
      case 'image': return 'image';
      case 'text': return 'file-text';
      case 'pdf': return 'file-text';
      case 'video': return 'play';
      case 'audio': return 'volume';
      default: return /\.(zip|tar|gz|tgz|7z|rar|xz|bz2)$/i.test(entry.name) ? 'archive' : 'file';
    }
  }

  function kindOf(entry) {
    if (entry.folder) { return '0'; }
    var dot = entry.name.lastIndexOf('.');
    return '1' + (dot > 0 ? entry.name.slice(dot + 1).toLowerCase() : '');
  }

  function leaf(path) { var i = path.lastIndexOf('/'); return i >= 0 ? path.slice(i + 1) : path; }
  function parent(path) { var i = path.lastIndexOf('/'); return i > 0 ? path.slice(0, i) : ''; }
  function join(folder, name) { return folder ? folder + '/' + name : name; }
  function say(text) { el.status.textContent = text; }

  function toast(message, tone) {
    if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone }); } else { say(message); }
  }

  // ------------------------------------------------------------------ talking to MatOS

  function token() { var t = $('[data-fm-token] input[name="__RequestVerificationToken"]', fm); return t ? t.value : ''; }

  function api(method, url, body) {
    var options = { method: method, credentials: 'same-origin', headers: { 'Accept': 'application/json' } };
    if (method !== 'GET') { options.headers.RequestVerificationToken = token(); }
    if (body !== undefined) { options.headers['Content-Type'] = 'application/json'; options.body = JSON.stringify(body); }
    return fetch(url, options).then(function (r) {
      return r.text().then(function (text) {
        var data = null;
        try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
        if (!r.ok) {
          var err = new Error((data && data.error) || ('MatOS answered ' + r.status + '.'));
          err.status = r.status;
          throw err;
        }
        return data;
      });
    });
  }

  function q(params) {
    return Object.keys(params).map(function (k) {
      var v = params[k];
      return Array.isArray(v) ? v.map(function (x) { return encodeURIComponent(k) + '=' + encodeURIComponent(x); }).join('&') : encodeURIComponent(k) + '=' + encodeURIComponent(v);
    }).join('&');
  }

  function fileUrl(volume, path, inline) { return '/api/files/file?' + q({ volume: volume, path: path }) + (inline ? '&inline=true' : ''); }

  // A job of the file manager: followed until it is done, then the folder is read again.
  function follow(job, what) {
    say(what + ' runs in the background. Activity shows how far it is.');
    toast(what + ' runs in the background.', 'info');
    var offset = 0;
    function poll() {
      fetch('/api/jobs/' + job + '/log?offset=' + offset, { credentials: 'same-origin' })
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (chunk) {
          if (!chunk) { return; }
          offset = chunk.offset;
          var last = (chunk.text || '').trim().split('\n').pop();
          if (last) { say(last); }
          if (!chunk.finished) { setTimeout(poll, 1500); return; }
          if (chunk.status === 'Succeeded') { toast(what + ' is done.', 'success'); } else { toast(what + ' did not work: ' + (chunk.error || 'see Activity.'), 'danger'); }
          reload();
          refreshTree();
        })
        .catch(function () { setTimeout(poll, 4000); });
    }
    setTimeout(poll, 800);
  }

  function problems(answer, what) {
    if (answer && answer.problems && answer.problems.length) {
      toast(what + ' not everything: ' + answer.problems.join(' '), 'warning');
      return true;
    }
    return false;
  }

  function fail(error) { toast(error && error.message ? error.message : String(error), 'danger'); }

  // ------------------------------------------------------------------ reading a folder

  function load(volume, path, options) {
    var o = options || {};
    state.volume = volume;
    state.path = path || '';
    state.mode = 'folder';
    if (!o.keepQuery) { state.query = ''; el.search.value = ''; }
    if (!o.keepChosen) { state.chosen.clear(); state.anchor = -1; state.focus = 0; }
    var ticket = ++state.loading;
    el.list.setAttribute('aria-busy', 'true');
    drawCrumbs();
    say('Loading …');
    return api('GET', '/api/files/list?' + q({ volume: volume, path: state.path }))
      .then(function (answer) {
        if (ticket !== state.loading) { return; }
        state.root = answer.root;
        state.entries = answer.entries;
        remember();
        render();
        markTree();
      })
      .catch(function (error) {
        if (ticket !== state.loading) { return; }
        if (error.status === 404 && state.path) { toast(error.message, 'warning'); return load(volume, parent(state.path)); }
        state.entries = [];
        if (window.console) { window.console.error(error); }
        render(error.message);
      })
      .catch(function (error) { if (window.console) { window.console.error(error); } say(error.message); })
      .then(function () { if (ticket === state.loading) { el.list.setAttribute('aria-busy', 'false'); } });
  }

  function reload() {
    if (state.mode === 'bin') { return openBin(); }
    if (state.mode === 'search') { return search(state.query); }
    return load(state.volume, state.path, { keepChosen: true });
  }

  function remember() {
    var url = '/Files?' + q({ volume: state.volume }) + (state.path ? '&' + q({ path: state.path }) : '');
    try { history.replaceState(null, '', url); } catch (e) { /* in a frame of another origin */ }
  }

  function search(text) {
    state.query = (text || '').trim();
    if (!state.query) { return load(state.volume, state.path, { keepQuery: false }); }
    state.mode = 'search';
    state.chosen.clear();
    var ticket = ++state.loading;
    el.list.setAttribute('aria-busy', 'true');
    return api('GET', '/api/files/search?' + q({ volume: state.volume, path: state.path, q: state.query }))
      .then(function (answer) {
        if (ticket !== state.loading) { return; }
        state.entries = answer.entries;
        render(null, answer.more);
      })
      .catch(function (error) { if (ticket === state.loading) { state.entries = []; render(error.message); } })
      .then(function () { if (ticket === state.loading) { el.list.setAttribute('aria-busy', 'false'); } });
  }

  function openBin() {
    state.mode = 'bin';
    state.chosen.clear();
    var ticket = ++state.loading;
    return api('GET', '/api/files/bin?' + q({ volume: state.volume }))
      .then(function (answer) {
        if (ticket !== state.loading) { return; }
        state.entries = answer.items.map(function (i) {
          return { name: i.name, path: i.id, id: i.id, folder: i.folder, size: i.size, modified: Date.parse(i.deletedAt) / 1000, origin: i.origin, preview: 'none' };
        });
        render();
      })
      .catch(function (error) { if (ticket === state.loading) { state.entries = []; render(error.message); } });
  }

  // ------------------------------------------------------------------ drawing

  function sorted(entries) {
    if (state.mode === 'bin') { return entries; }
    var key = state.sort;
    var collator = new Intl.Collator(lang, { numeric: true, sensitivity: 'base' });
    var list = entries.slice().sort(function (a, b) {
      if (a.folder !== b.folder) { return a.folder ? -1 : 1; }
      var r = key === 'size' ? a.size - b.size : key === 'modified' ? a.modified - b.modified : key === 'kind' ? collator.compare(kindOf(a), kindOf(b)) : 0;
      return r || collator.compare(a.name, b.name);
    });
    if (state.desc) {
      var folders = list.filter(function (e) { return e.folder; }).reverse();
      var files = list.filter(function (e) { return !e.folder; }).reverse();
      list = folders.concat(files);
    }
    return list;
  }

  function render(error, more) {
    state.entries = sorted(state.entries);
    var writable = state.root ? state.root.writable : false;
    $$('[data-write]', fm).forEach(function (b) { b.hidden = !writable || state.mode === 'bin'; });
    el.bin.hidden = !(state.root && state.root.hasBin) || state.mode === 'bin';
    el.warning.hidden = !(state.root && state.root.warning);
    el.warningText.textContent = state.root && state.root.warning ? state.root.warning : '';
    drawCrumbs();
    el.list.textContent = '';
    el.list.className = 'mv-fm__list' + (state.view === 'grid' ? ' mv-fm__list--grid' : '');
    $$('[data-fm-view]', fm).forEach(function (b) { b.setAttribute('aria-pressed', b.getAttribute('data-fm-view') === state.view ? 'true' : 'false'); });
    el.sort.value = state.sort;
    el.dir.setAttribute('aria-pressed', state.desc ? 'true' : 'false');
    el.dir.setAttribute('aria-label', state.desc ? 'Descending (click for ascending)' : 'Ascending (click for descending)');

    if (error || state.entries.length === 0) {
      el.empty.hidden = false;
      el.emptyTitle.textContent = error ? 'This could not be read' : state.mode === 'search' ? 'Nothing found' : state.mode === 'bin' ? 'The bin is empty' : 'This folder is empty';
      el.emptyText.textContent = error || (state.mode === 'search' ? 'Nothing below this folder has “' + state.query + '” in its name.'
        : state.mode === 'bin' ? 'What you delete in this volume waits here until you empty the bin.'
        : writable ? 'Drop files here, or upload them.' : 'There is nothing here.');
    } else {
      el.empty.hidden = true;
      if (state.mode === 'bin') { drawBinBar(); }
      (state.view === 'grid' ? drawGrid : drawTable)();
    }

    var folders = state.entries.filter(function (e) { return e.folder; }).length;
    var files = state.entries.length - folders;
    var total = state.entries.reduce(function (s, e) { return s + (e.folder ? 0 : e.size); }, 0);
    if (!error) {
      say((state.mode === 'search' ? 'Found: ' : state.mode === 'bin' ? 'In the bin: ' : '') + folders + (folders === 1 ? ' folder, ' : ' folders, ') + files + (files === 1 ? ' file' : ' files')
        + (files ? ' (' + size(total) + ')' : '') + (more ? '. There are more: search for more of the name.' : '.'));
    }
    syncChosen();
  }

  function drawCrumbs() {
    el.crumbs.textContent = '';
    var trail = [{ name: state.volume, path: '' }];
    if (state.path) {
      var acc = '';
      state.path.split('/').forEach(function (s) { acc = join(acc, s); trail.push({ name: s, path: acc }); });
    }
    trail.forEach(function (step, i) {
      var li = node('li');
      var last = i === trail.length - 1 && state.mode === 'folder';
      if (last) {
        li.setAttribute('aria-current', 'page');
        if (i === 0) { li.appendChild(icon(state.root && state.root.share ? 'server' : 'hard-drive')); }
        li.appendChild(document.createTextNode(step.name));
      } else {
        var a = node('a');
        a.href = '/Files?' + q({ volume: state.volume }) + (step.path ? '&' + q({ path: step.path }) : '');
        if (i === 0) { a.appendChild(icon(state.root && state.root.share ? 'server' : 'hard-drive')); }
        a.appendChild(document.createTextNode(step.name));
        a.setAttribute('data-fm-crumb', step.path);
        a.setAttribute('data-fm-drop-volume', state.volume);
        a.setAttribute('data-fm-drop-path', step.path);
        li.appendChild(a);
      }
      el.crumbs.appendChild(li);
    });
    if (state.mode !== 'folder') {
      el.crumbs.appendChild(node('li', null, state.mode === 'bin' ? 'Bin' : 'Search: ' + state.query)).setAttribute('aria-current', 'page');
    }
  }

  function check(entry, i) {
    var box = node('input');
    box.type = 'checkbox';
    box.tabIndex = -1;
    box.setAttribute('data-fm-check', '');
    box.setAttribute('aria-label', 'Choose ' + entry.name);
    box.checked = state.chosen.has(entry.path);
    box.setAttribute('data-index', i);
    return box;
  }

  function drawTable() {
    var wrap = node('div', 'mat-table-wrap');
    var table = node('table', 'mat-table mat-table--compact mv-fm__table');
    table.setAttribute('role', 'grid');
    table.setAttribute('aria-multiselectable', 'true');
    var caption = node('caption', 'mat-sr-only', state.mode === 'bin' ? 'The bin' : 'Files');
    table.appendChild(caption);
    var head = node('thead');
    var hr = node('tr');
    var all = node('th', 'mat-table__select');
    all.scope = 'col';
    var allBox = node('input');
    allBox.type = 'checkbox';
    allBox.setAttribute('data-fm-all', '');
    allBox.setAttribute('aria-label', 'Choose everything');
    all.appendChild(allBox);
    hr.appendChild(all);
    [['Name', ''], [state.mode === 'bin' ? 'Deleted' : 'Changed', 'mat-hide-sm'], [state.mode === 'search' ? 'Folder' : state.mode === 'bin' ? 'From' : 'Kind', 'mat-hide-sm'], ['Size', 'mat-num']]
      .forEach(function (c) { var th = node('th', c[1], c[0]); th.scope = 'col'; hr.appendChild(th); });
    head.appendChild(hr);
    table.appendChild(head);
    var body = node('tbody');
    state.entries.forEach(function (entry, i) {
      var tr = node('tr', 'mv-fm__row');
      item(tr, entry, i);
      var sel = node('td', 'mat-table__select');
      sel.setAttribute('data-label', 'Choose');
      sel.appendChild(check(entry, i));
      tr.appendChild(sel);
      var name = node('td', 'mv-fm__name');
      name.setAttribute('data-label', 'Name');
      var ico = node('span', 'mv-fm__icon' + (entry.folder ? ' mv-fm__icon--folder' : ''));
      ico.appendChild(icon(iconOf(entry)));
      name.appendChild(ico);
      name.appendChild(node('span', 'mv-fm__label', entry.name));
      tr.appendChild(name);
      var changed = node('td', 'mat-hide-sm mat-muted', when(entry.modified));
      changed.setAttribute('data-label', state.mode === 'bin' ? 'Deleted' : 'Changed');
      tr.appendChild(changed);
      var third = node('td', 'mat-hide-sm mat-muted', state.mode === 'search' ? (parent(entry.path) || '/') : state.mode === 'bin' ? (parent(entry.origin) || '/') : entry.folder ? 'Folder' : kindOf(entry).slice(1).toUpperCase() || 'File');
      third.setAttribute('data-label', state.mode === 'search' ? 'Folder' : state.mode === 'bin' ? 'From' : 'Kind');
      tr.appendChild(third);
      var bytes = node('td', 'mat-num mat-muted', entry.folder ? '' : size(entry.size));
      bytes.setAttribute('data-label', 'Size');
      tr.appendChild(bytes);
      body.appendChild(tr);
    });
    table.appendChild(body);
    wrap.appendChild(table);
    el.list.appendChild(wrap);
  }

  function drawGrid() {
    var grid = node('div', 'mat-gallery mv-fm__grid');
    grid.setAttribute('role', 'grid');
    grid.setAttribute('aria-multiselectable', 'true');
    grid.setAttribute('aria-label', state.mode === 'bin' ? 'The bin' : 'Files');
    state.entries.forEach(function (entry, i) {
      var tile = node('div', 'mat-tile mv-fm__tile');
      item(tile, entry, i);
      var media = node('div', 'mat-tile__media mv-fm__media' + (entry.folder ? ' mv-fm__icon--folder' : ''));
      if (entry.preview === 'image' && entry.size <= 25 * 1024 * 1024 && state.mode !== 'bin') {
        var img = node('img');
        img.loading = 'lazy';
        img.alt = '';
        img.decoding = 'async';
        img.src = fileUrl(state.volume, entry.path, true);
        img.addEventListener('error', function () { media.textContent = ''; media.appendChild(icon('image')); });
        media.appendChild(img);
      } else {
        media.appendChild(icon(iconOf(entry)));
      }
      tile.appendChild(media);
      var bodyEl = node('div', 'mat-tile__body mv-fm__tilebody');
      var box = check(entry, i);
      box.classList.add('mv-fm__tilecheck');
      bodyEl.appendChild(box);
      var title = node('span', 'mat-tile__title mv-fm__label', entry.name);
      title.title = entry.name;
      bodyEl.appendChild(title);
      bodyEl.appendChild(node('span', 'mat-tile__meta', entry.folder ? (state.mode === 'search' ? parent(entry.path) || '/' : 'Folder') : size(entry.size)));
      tile.appendChild(bodyEl);
      grid.appendChild(tile);
    });
    el.list.appendChild(grid);
  }

  function drawBinBar() {
    var bar = node('div', 'mat-btn-row mat-btn-row--plain mv-fm__binbar');
    var back = node('button', 'mat-btn mat-btn--secondary mat-btn--sm');
    back.type = 'button';
    back.appendChild(icon('back'));
    back.appendChild(node('span', null, 'Back to the files'));
    back.addEventListener('click', function () { load(state.volume, state.path); });
    var restore = node('button', 'mat-btn mat-btn--primary mat-btn--sm');
    restore.type = 'button';
    restore.setAttribute('data-fm-act', 'restore');
    restore.appendChild(icon('restore'));
    restore.appendChild(node('span', null, 'Put back'));
    var empty = node('button', 'mat-btn mat-btn--danger mat-btn--sm');
    empty.type = 'button';
    empty.setAttribute('data-fm-act', 'emptybin');
    empty.appendChild(icon('trash'));
    empty.appendChild(node('span', null, 'Empty the bin'));
    bar.appendChild(back);
    bar.appendChild(restore);
    bar.appendChild(node('span', 'mat-btn-row__spacer'));
    bar.appendChild(empty);
    el.list.appendChild(bar);
  }

  // The attributes every row or tile has: what it is, its place in the list, its tab stop, and that it can be dragged (and a folder dropped onto).
  function item(n, entry, i) {
    n.setAttribute('data-fm-item', '');
    n.setAttribute('data-index', i);
    n.setAttribute('data-path', entry.path);
    n.setAttribute('role', 'row');
    n.setAttribute('aria-selected', state.chosen.has(entry.path) ? 'true' : 'false');
    n.tabIndex = i === state.focus ? 0 : -1;
    if (state.mode !== 'bin') {
      n.draggable = true;
      if (entry.folder) { n.setAttribute('data-fm-drop-volume', state.volume); n.setAttribute('data-fm-drop-path', entry.path); }
    }
    n.setAttribute('aria-label', entry.name + (entry.folder ? ', folder' : ', ' + size(entry.size)));
  }

  function items() { return $$('[data-fm-item]', el.list); }

  // The place of a row or tile in the list, by the path it shows (never by a number drawn earlier: the list may have been read again since).
  function indexOf(n) {
    var path = n.getAttribute('data-path');
    var i = state.entries.findIndex(function (e) { return e.path === path; });
    return i >= 0 ? i : +n.getAttribute('data-index');
  }

  function syncChosen() {
    var count = state.chosen.size;
    items().forEach(function (n) {
      var entry = state.entries[indexOf(n)];
      var on = state.chosen.has(entry.path);
      n.setAttribute('aria-selected', on ? 'true' : 'false');
      n.classList.toggle('is-selected', on);
      var box = $('[data-fm-check]', n);
      if (box) { box.checked = on; }
    });
    var all = $('[data-fm-all]', el.list);
    if (all) { all.checked = count > 0 && count === state.entries.length; all.indeterminate = count > 0 && count < state.entries.length; }
    // The bar keeps its place while nothing is chosen (only hidden), so the rows never move between the two clicks of a double click.
    var idle = count === 0 || state.mode === 'bin';
    el.bulk.classList.toggle('is-idle', idle);
    el.bulk.setAttribute('aria-hidden', idle ? 'true' : 'false');
    el.bulk.hidden = state.mode === 'bin';
    el.count.textContent = count;
  }

  function chosenEntries() {
    var list = state.entries.filter(function (e) { return state.chosen.has(e.path); });
    if (list.length === 0 && state.entries[state.focus] && document.activeElement && document.activeElement.closest && document.activeElement.closest('[data-fm-item]')) {
      list = [state.entries[state.focus]];
    }
    return list;
  }

  function choose(index, how) {
    var entry = state.entries[index];
    if (!entry) { return; }
    if (how === 'toggle') {
      if (state.chosen.has(entry.path)) { state.chosen.delete(entry.path); } else { state.chosen.add(entry.path); }
      state.anchor = index;
    } else if (how === 'range' && state.anchor >= 0) {
      var a = Math.min(state.anchor, index);
      var b = Math.max(state.anchor, index);
      state.chosen.clear();
      for (var i = a; i <= b; i++) { state.chosen.add(state.entries[i].path); }
    } else {
      state.chosen.clear();
      state.chosen.add(entry.path);
      state.anchor = index;
    }
    setFocus(index, false);
    syncChosen();
  }

  function setFocus(index, move) {
    var list = items();
    if (!list.length) { return; }
    index = Math.max(0, Math.min(list.length - 1, index));
    state.focus = index;
    list.forEach(function (n, i) { n.tabIndex = i === index ? 0 : -1; });
    if (move !== false) { list[index].focus(); list[index].scrollIntoView({ block: 'nearest' }); }
  }

  function columns() {
    if (state.view !== 'grid') { return 1; }
    var list = items();
    if (list.length < 2) { return 1; }
    var top = list[0].offsetTop;
    var n = 0;
    while (n < list.length && list[n].offsetTop === top) { n++; }
    return Math.max(1, n);
  }

  // ------------------------------------------------------------------ opening

  function open(entry) {
    if (!entry) { return; }
    if (state.mode === 'bin') { return; }
    if (entry.folder) { return load(state.volume, entry.path); }
    preview(entry);
  }

  function preview(entry) {
    var body = $('[data-fm-preview-body]', el.preview);
    body.textContent = '';
    $('[data-fm-preview-title]', el.preview).textContent = entry.name;
    var download = $('[data-fm-preview-download]', el.preview);
    download.href = fileUrl(state.volume, entry.path, false);
    el.preview._entry = entry;
    var url = fileUrl(state.volume, entry.path, true);
    var media;
    switch (entry.preview) {
      case 'image':
        if (entry.size > 25 * 1024 * 1024) { media = nothing(entry, 'This picture is larger than 25 MB: download it to look at it.'); break; }
        media = node('img', 'mv-fm__previewimg');
        media.alt = entry.name;
        media.src = url;
        break;
      case 'video':
        media = node('video', 'mv-fm__previewmedia');
        media.controls = true;
        media.preload = 'metadata';
        media.src = url;
        break;
      case 'audio':
        media = node('audio', 'mv-fm__previewaudio');
        media.controls = true;
        media.preload = 'metadata';
        media.src = url;
        break;
      case 'pdf':
        media = node('iframe', 'mv-fm__previewpdf');
        media.title = entry.name;
        media.src = url;
        break;
      case 'text':
        media = node('pre', 'mat-code mv-fm__previewtext', 'Loading…');
        api('GET', '/api/files/text?' + q({ volume: state.volume, path: entry.path }))
          .then(function (answer) {
            if (answer.binary) { body.textContent = ''; body.appendChild(nothing(entry, 'This file is not text.')); return; }
            media.textContent = answer.text + (answer.truncated ? '\n\n… (only the first 512 KB are shown: download it for the rest)' : '');
          })
          .catch(function (error) { media.textContent = error.message; });
        break;
      default:
        media = nothing(entry, 'There is no preview of this kind of file.');
    }
    body.appendChild(media);
    if (!el.preview.open) { el.preview.showModal(); }
  }

  function nothing(entry, text) {
    var box = node('div', 'mat-empty');
    var i = node('span', 'mat-empty__icon');
    i.appendChild(icon(iconOf(entry)));
    box.appendChild(i);
    box.appendChild(node('div', 'mat-empty__title', entry.name));
    box.appendChild(node('p', null, text + ' ' + size(entry.size) + '.'));
    var a = node('a', 'mat-btn mat-btn--primary');
    a.href = fileUrl(state.volume, entry.path, false);
    a.appendChild(icon('download'));
    a.appendChild(node('span', null, 'Download'));
    box.appendChild(a);
    return box;
  }

  function step(delta) {
    var current = el.preview._entry;
    var files = state.entries.filter(function (e) { return !e.folder; });
    var at = files.findIndex(function (e) { return current && e.path === current.path; });
    var next = files[(at + delta + files.length) % files.length];
    if (next) { stopMedia(); preview(next); }
  }

  function stopMedia() { $$('video, audio', el.preview).forEach(function (m) { m.pause(); m.removeAttribute('src'); m.load(); }); }

  el.preview.addEventListener('close', function () { stopMedia(); $('[data-fm-preview-body]', el.preview).textContent = ''; });
  $('[data-fm-preview-prev]', el.preview).addEventListener('click', function () { step(-1); });
  $('[data-fm-preview-next]', el.preview).addEventListener('click', function () { step(1); });
  el.preview.addEventListener('keydown', function (e) {
    if (e.target.matches && e.target.matches('video, audio')) { return; }
    if (e.key === 'ArrowLeft') { e.preventDefault(); step(-1); }
    if (e.key === 'ArrowRight') { e.preventDefault(); step(1); }
  });

  // ------------------------------------------------------------------ the actions

  function act(name) {
    hideMenus();
    var chosen = chosenEntries();
    switch (name) {
      case 'open': return chosen[0] && open(chosen[0]);
      case 'download': return download(chosen);
      case 'rename': return chosen[0] && rename(chosen[0]);
      case 'copy': return pickTarget(chosen, false);
      case 'move': return pickTarget(chosen, true);
      case 'duplicate': return chosen.length && transfer(chosen.map(function (e) { return e.path; }), state.volume, state.volume, state.path, false);
      case 'link': return chosen[0] && copyText(state.volume + ':/' + chosen[0].path);
      case 'delete': return remove(chosen);
      case 'clear': state.chosen.clear(); return syncChosen();
      case 'newfolder': return newFolder();
      case 'upload': return el.file.click();
      case 'paste': return paste();
      case 'selectall': state.entries.forEach(function (e) { state.chosen.add(e.path); }); return syncChosen();
      case 'refresh': return reload();
      case 'restore': return restore(chosen);
      case 'emptybin': return emptyBin();
    }
  }

  function download(chosen) {
    if (!chosen.length) { return; }
    var url = chosen.length === 1 && !chosen[0].folder
      ? fileUrl(state.volume, chosen[0].path, false)
      : '/api/files/zip?' + q({ volume: state.volume, path: chosen.map(function (e) { return e.path; }) });
    if (state.mode === 'search' && chosen.length > 1 && chosen.some(function (e) { return parent(e.path) !== parent(chosen[0].path); })) {
      toast('A zip takes the files of one folder: choose them in one folder.', 'warning');
      return;
    }
    var a = node('a');
    a.href = url;
    a.download = '';
    document.body.appendChild(a);
    a.click();
    a.remove();
  }

  function copyText(text) {
    if (navigator.clipboard) { navigator.clipboard.writeText(text).then(function () { toast('Copied: ' + text, 'success'); }); }
  }

  function ask(message, value, ok) {
    return window.MatUi && window.MatUi.prompt ? window.MatUi.prompt(message, { value: value || '', ok: ok }) : Promise.resolve(window.prompt(message, value || ''));
  }

  function confirmIt(message, ok, danger) {
    return window.MatUi && window.MatUi.confirm ? window.MatUi.confirm(message, { ok: ok, danger: danger }) : Promise.resolve(window.confirm(message));
  }

  function newFolder() {
    ask('The name of the new folder', '', 'Make it').then(function (name) {
      if (!name) { return; }
      api('POST', '/api/files/folder', { volume: state.volume, folder: state.path, name: name.trim() })
        .then(function () { toast('The folder ' + name.trim() + ' was made.', 'success'); return load(state.volume, state.path); })
        .then(function () {
          var i = state.entries.findIndex(function (e) { return e.name === name.trim(); });
          if (i >= 0) { choose(i); setFocus(i); }
          refreshTree();
        })
        .catch(fail);
    });
  }

  function rename(entry) {
    ask('The new name of ' + entry.name, entry.name, 'Rename').then(function (name) {
      if (!name || name.trim() === entry.name) { return; }
      api('POST', '/api/files/rename', { volume: state.volume, path: entry.path, name: name.trim() })
        .then(function () { toast(entry.name + ' is called ' + name.trim() + ' now.', 'success'); state.chosen.clear(); reload(); if (entry.folder) { refreshTree(); } })
        .catch(fail);
    });
  }

  function remove(chosen) {
    if (!chosen.length) { return; }
    var names = chosen.length === 1 ? '“' + chosen[0].name + '”' : chosen.length + ' items';
    var bin = state.root && state.root.hasBin;
    var go = bin ? Promise.resolve(true)
      : confirmIt('Delete ' + names + ' for good? ' + (state.root && state.root.app ? 'The volume belongs to ' + state.root.app + ', which may stop working. ' : '') + 'This cannot be undone.', 'Delete for good', true);
    go.then(function (yes) {
      if (!yes) { return; }
      api('POST', '/api/files/delete', { volume: state.volume, paths: chosen.map(function (e) { return e.path; }), forever: false })
        .then(function (answer) {
          if (answer.job) { return follow(answer.job, 'Deleting ' + names); }
          if (!problems(answer, 'Deleted')) { toast(answer.bin ? names + ' went to the bin.' : names + ' deleted.', 'success'); }
          state.chosen.clear();
          reload();
          if (chosen.some(function (e) { return e.folder; })) { refreshTree(); }
        })
        .catch(fail);
    });
  }

  function restore(chosen) {
    if (!chosen.length) { toast('Choose what to put back.', 'info'); return; }
    api('POST', '/api/files/bin/restore', { volume: state.volume, ids: chosen.map(function (e) { return e.id; }) })
      .then(function (answer) { if (!problems(answer, 'Put back')) { toast((chosen.length === 1 ? chosen[0].name + ' is' : chosen.length + ' items are') + ' back.', 'success'); } openBin(); refreshTree(); })
      .catch(fail);
  }

  function emptyBin() {
    var chosen = chosenEntries();
    var some = chosen.length > 0;
    confirmIt(some ? 'Delete ' + chosen.length + ' of the bin for good? This cannot be undone.' : 'Empty the bin of ' + state.volume + '? Everything in it is deleted for good.', some ? 'Delete for good' : 'Empty the bin', true)
      .then(function (yes) {
        if (!yes) { return; }
        api('POST', '/api/files/bin/empty', { volume: state.volume, ids: some ? chosen.map(function (e) { return e.id; }) : null })
          .then(function (answer) { follow(answer.job, some ? 'Deleting from the bin' : 'Emptying the bin'); })
          .catch(fail);
      });
  }

  function transfer(paths, fromVolume, toVolume, toFolder, move) {
    var what = (move ? 'Moving ' : 'Copying ') + (paths.length === 1 ? leaf(paths[0]) : paths.length + ' items');
    return api('POST', '/api/files/transfer', { items: paths.map(function (p) { return { volume: fromVolume, path: p }; }), toVolume: toVolume, toFolder: toFolder, move: move })
      .then(function (answer) {
        if (answer.job) { return follow(answer.job, what); }
        if (!problems(answer, move ? 'Moved' : 'Copied')) { toast(what.replace('Moving', 'Moved').replace('Copying', 'Copied') + '.', 'success'); }
        state.chosen.clear();
        reload();
        refreshTree();
      })
      .catch(fail);
  }

  function paste() {
    var c = state.clipboard;
    if (!c || !c.items.length) { toast('Copy or cut something first (Ctrl+C, Ctrl+X).', 'info'); return; }
    transfer(c.items, c.volume, state.volume, state.path, c.move);
    if (c.move) { state.clipboard = null; }
  }

  // ------------------------------------------------------------------ the dialog that chooses a folder

  var target = { tree: $('[data-fm-target-tree]', el.target), ok: $('[data-fm-target-ok]', el.target), chosen: null, entries: [], move: false };

  function treeItem(volume, path, name, share, lazy) {
    var li = node('li', 'mat-tree__item');
    if (lazy) { li.setAttribute('data-lazy', ''); }
    li.setAttribute('data-value', volume + '\u0000' + path);
    li.setAttribute('data-fm-volume', volume);
    li.setAttribute('data-fm-path', path);
    li.setAttribute('data-fm-drop-volume', volume);
    li.setAttribute('data-fm-drop-path', path);
    var row = node('div', 'mat-tree__row');
    var ico = node('span', 'mat-tree__icon' + (path ? ' mat-tree__icon--folder' : ''));
    if (path) { ico.appendChild(icon('folder')); ico.appendChild(icon('folder-open')); } else { ico.appendChild(icon(share ? 'server' : 'hard-drive')); }
    row.appendChild(ico);
    row.appendChild(node('span', 'mat-tree__label', name));
    li.appendChild(row);
    return li;
  }

  function folderChildren(volume, path) {
    return api('GET', '/api/files/list?' + q({ volume: volume, path: path })).then(function (answer) {
      var frag = document.createElement('div');
      answer.entries.filter(function (e) { return e.folder; }).forEach(function (e) { frag.appendChild(treeItem(volume, e.path, e.name, false, true)); });
      return frag.innerHTML;
    });
  }

  function pickTarget(chosen, move) {
    if (!chosen.length) { return; }
    target.entries = chosen;
    target.move = move;
    target.chosen = null;
    target.ok.disabled = true;
    $('[data-fm-target-title]', el.target).textContent = (move ? 'Move ' : 'Copy ') + (chosen.length === 1 ? '“' + chosen[0].name + '”' : chosen.length + ' items') + ' to';
    $('[data-fm-target-ok-text]', el.target).textContent = move ? 'Move here' : 'Copy here';
    target.tree.textContent = '';
    target.tree.setAttribute('data-tree', '');
    delete target.tree._matTree;
    api('GET', '/api/files/roots').then(function (roots) {
      roots.filter(function (r) { return r.writable; }).forEach(function (r) { target.tree.appendChild(treeItem(r.name, '', r.name, r.share, true)); });
      if (window.MatUi && window.MatUi.tree) { window.MatUi.tree.init(target.tree.parentNode); }
    }).catch(fail);
    el.target.showModal();
  }

  target.tree.addEventListener('mat:tree-load', function (e) {
    var it = e.detail.item;
    folderChildren(it.getAttribute('data-fm-volume'), it.getAttribute('data-fm-path'))
      .then(function (html) { window.MatUi.tree.setChildren(it, html); })
      .catch(function () { window.MatUi.tree.setChildren(it, null); });
  });
  target.tree.addEventListener('mat:tree-select', function (e) {
    var it = e.detail.item;
    target.chosen = { volume: it.getAttribute('data-fm-volume'), path: it.getAttribute('data-fm-path') };
    target.ok.disabled = false;
  });
  target.ok.addEventListener('click', function () {
    if (!target.chosen) { return; }
    el.target.close();
    transfer(target.entries.map(function (x) { return x.path; }), state.volume, target.chosen.volume, target.chosen.path, target.move);
  });

  // ------------------------------------------------------------------ the tree at the left

  el.tree.addEventListener('mat:tree-load', function (e) {
    var it = e.detail.item;
    folderChildren(it.getAttribute('data-fm-volume'), it.getAttribute('data-fm-path'))
      .then(function (html) { window.MatUi.tree.setChildren(it, html); markTree(); })
      .catch(function () { window.MatUi.tree.setChildren(it, null); });
  });

  el.tree.addEventListener('mat:tree-select', function (e) {
    var it = e.detail.item;
    var volume = it.getAttribute('data-fm-volume');
    var path = it.getAttribute('data-fm-path') || '';
    if (volume !== state.volume || path !== state.path || state.mode !== 'folder') { load(volume, path); }
    fm.classList.remove('is-side-open');
  });

  function markTree() {
    var wanted = $$('.mat-tree__item', el.tree).filter(function (i) { return i.getAttribute('data-fm-volume') === state.volume && (i.getAttribute('data-fm-path') || '') === state.path; })[0];
    $$('.mat-tree__item[aria-selected="true"]', el.tree).forEach(function (i) { if (i !== wanted) { i.setAttribute('aria-selected', 'false'); } });
    if (wanted) { wanted.setAttribute('aria-selected', 'true'); }
  }

  // Folders changed: the open items of the tree that are loaded already are loaded again when they open next.
  function refreshTree() {
    $$('.mat-tree__item', el.tree).forEach(function (i) {
      if (i.getAttribute('data-fm-volume') !== state.volume) { return; }
      var group = $(':scope > .mat-tree__group', i);
      if (group && i.getAttribute('aria-expanded') === 'true') {
        folderChildren(i.getAttribute('data-fm-volume'), i.getAttribute('data-fm-path') || '')
          .then(function (html) { window.MatUi.tree.setChildren(i, html); markTree(); })
          .catch(function () { /* stays as it is */ });
      }
    });
  }

  $('[data-fm-side]', fm).addEventListener('click', function () {
    var open = fm.classList.toggle('is-side-open');
    this.setAttribute('aria-expanded', open ? 'true' : 'false');
  });

  // ------------------------------------------------------------------ uploads

  var queue = [];
  var uploading = false;

  function addUploads(files, folder) {
    files.forEach(function (f) {
      if (MAX && f.file.size > MAX) { toast(f.file.name + ' is larger than ' + size(MAX) + ' and is not uploaded.', 'warning'); return; }
      queue.push({ file: f.file, volume: state.volume, path: join(folder, f.relative || f.file.name), row: uploadRow(f.relative || f.file.name) });
    });
    el.uploads.hidden = queue.length === 0 && !$('[data-fm-upload-row]', el.uploadList);
    next();
  }

  function uploadRow(name) {
    var li = node('li', 'mat-listgroup__item mv-fm__upload');
    li.setAttribute('data-fm-upload-row', '');
    var text = node('div', 'mv-fm__uploadtext');
    text.appendChild(node('span', 'mv-fm__label', name));
    var state2 = node('small', 'mat-muted', 'Waiting');
    text.appendChild(state2);
    li.appendChild(text);
    var meter = node('progress', 'mat-meter mat-meter--sm mv-fm__uploadmeter');
    meter.max = 100;
    meter.value = 0;
    meter.setAttribute('aria-label', 'Upload of ' + name);
    li.appendChild(meter);
    el.uploadList.appendChild(li);
    el.uploads.hidden = false;
    return { li: li, text: state2, meter: meter };
  }

  function next() {
    if (uploading) { return; }
    var job = queue.shift();
    if (!job) { return; }
    uploading = true;
    upload(job, false).then(function () { uploading = false; if (job.volume === state.volume && parent(job.path) === state.path) { reload(); } next(); });
  }

  function makeFolders(job) {
    // A dropped folder: its folders are made first (one by one, those that are there already are fine).
    var parts = job.path.split('/');
    var chain = Promise.resolve();
    var base = state.path;
    var rel = job.path.slice(base ? base.length + 1 : 0).split('/');
    rel.pop();
    var acc = base;
    rel.forEach(function (segment) {
      var folder = acc;
      acc = join(acc, segment);
      chain = chain.then(function () { return api('POST', '/api/files/folder', { volume: job.volume, folder: folder, name: segment }).catch(function () { /* there already */ }); });
    });
    return parts.length > 1 ? chain : Promise.resolve();
  }

  function upload(job, overwrite) {
    job.row.text.textContent = 'Uploading';
    return makeFolders(job).then(function () { return sendParts(job, overwrite, 0); }).then(function () {
      job.row.meter.value = 100;
      job.row.text.textContent = 'Done (' + size(job.file.size) + ')';
      job.row.li.classList.add('is-done');
    }).catch(function (error) {
      if (error.status === 409 && !overwrite) {
        return confirmIt('“' + leaf(job.path) + '” is there already. Replace it?', 'Replace', false).then(function (yes) {
          if (yes) { return upload(job, true); }
          job.row.text.textContent = 'Not uploaded: the file is there already.';
        });
      }
      job.row.text.textContent = 'Not uploaded: ' + error.message;
      job.row.li.classList.add('is-failed');
    });
  }

  function sendParts(job, overwrite, offset) {
    var total = job.file.size;
    var end = Math.min(total, offset + PART);
    var blob = job.file.slice(offset, end);
    return new Promise(function (resolve, reject) {
      var xhr = new XMLHttpRequest();
      xhr.open('PUT', '/api/files/upload?' + q({ volume: job.volume, path: job.path, offset: offset, total: total, overwrite: overwrite ? 'true' : 'false' }));
      xhr.setRequestHeader('RequestVerificationToken', token());
      xhr.setRequestHeader('Content-Type', 'application/octet-stream');
      xhr.upload.addEventListener('progress', function (e) {
        if (e.lengthComputable && total > 0) { job.row.meter.value = Math.floor(((offset + e.loaded) / total) * 100); }
      });
      xhr.addEventListener('load', function () {
        var data = null;
        try { data = JSON.parse(xhr.responseText); } catch (e) { data = null; }
        if (xhr.status >= 200 && xhr.status < 300) { resolve(data || {}); return; }
        var err = new Error((data && data.error) || ('MatOS answered ' + xhr.status + '.'));
        err.status = xhr.status;
        reject(err);
      });
      xhr.addEventListener('error', function () { reject(new Error('The connection broke off.')); });
      xhr.send(blob);
    }).then(function (answer) {
      if (answer.done || end >= total) { return answer; }
      return sendParts(job, overwrite, end);
    });
  }

  $('[data-fm-uploads-close]', fm).addEventListener('click', function () {
    $$('.mv-fm__upload.is-done, .mv-fm__upload.is-failed', el.uploadList).forEach(function (r) { r.remove(); });
    el.uploads.hidden = !el.uploadList.children.length;
  });

  el.file.addEventListener('change', function () {
    addUploads(Array.prototype.slice.call(el.file.files).map(function (f) { return { file: f }; }), state.path);
    el.file.value = '';
  });

  // The files of a drop, the folders walked (webkitGetAsEntry): [{file, relative}].
  function dropped(dt) {
    var entries = Array.prototype.slice.call(dt.items || []).map(function (i) { return i.webkitGetAsEntry ? i.webkitGetAsEntry() : null; }).filter(Boolean);
    if (!entries.length) { return Promise.resolve(Array.prototype.slice.call(dt.files || []).map(function (f) { return { file: f }; })); }
    var out = [];
    function walk(entry, prefix) {
      if (entry.isFile) {
        return new Promise(function (resolve) { entry.file(function (f) { out.push({ file: f, relative: prefix + f.name }); resolve(); }, function () { resolve(); }); });
      }
      if (entry.isDirectory) {
        var reader = entry.createReader();
        return new Promise(function (resolve) {
          var all = [];
          (function readSome() {
            reader.readEntries(function (batch) {
              if (!batch.length) { Promise.all(all.map(function (c) { return walk(c, prefix + entry.name + '/'); })).then(resolve); return; }
              all = all.concat(Array.prototype.slice.call(batch));
              readSome();
            }, function () { resolve(); });
          })();
        });
      }
      return Promise.resolve();
    }
    return Promise.all(entries.map(function (e) { return walk(e, ''); })).then(function () { return out; });
  }

  // ------------------------------------------------------------------ dragging

  var dragging = null; // {volume, paths}

  function dropTarget(e) { return e.target.closest && e.target.closest('[data-fm-drop-volume]'); }

  fm.addEventListener('dragstart', function (e) {
    var n = e.target.closest && e.target.closest('[data-fm-item]');
    if (!n || state.mode === 'bin') { return; }
    var entry = state.entries[indexOf(n)];
    if (!state.chosen.has(entry.path)) { choose(indexOf(n)); }
    dragging = { volume: state.volume, paths: chosenEntries().map(function (x) { return x.path; }) };
    e.dataTransfer.effectAllowed = 'copyMove';
    e.dataTransfer.setData('text/plain', dragging.paths.join('\n'));
  });

  fm.addEventListener('dragend', function () { dragging = null; clearDropMarks(); });

  function clearDropMarks() { $$('.is-drop', fm).forEach(function (n) { n.classList.remove('is-drop'); }); fm.classList.remove('is-dropping'); }

  fm.addEventListener('dragover', function (e) {
    var t = dropTarget(e);
    var files = !dragging && e.dataTransfer && Array.prototype.indexOf.call(e.dataTransfer.types || [], 'Files') >= 0;
    if (dragging && t) {
      if (dragging.paths.indexOf(t.getAttribute('data-fm-drop-path')) >= 0 && dragging.volume === t.getAttribute('data-fm-drop-volume')) { return; }
      e.preventDefault();
      e.dataTransfer.dropEffect = e.ctrlKey || e.altKey || dragging.volume !== t.getAttribute('data-fm-drop-volume') ? 'copy' : 'move';
      clearDropMarks();
      t.classList.add('is-drop');
    } else if (files && state.root && state.root.writable && state.mode === 'folder') {
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
      clearDropMarks();
      fm.classList.add('is-dropping');
      if (t && t.closest('[data-fm-item]')) { t.classList.add('is-drop'); }
    }
  });

  fm.addEventListener('dragleave', function (e) { if (!fm.contains(e.relatedTarget)) { clearDropMarks(); } });

  fm.addEventListener('drop', function (e) {
    var t = dropTarget(e);
    if (dragging) {
      if (!t) { return; }
      e.preventDefault();
      var toVolume = t.getAttribute('data-fm-drop-volume');
      var toPath = t.getAttribute('data-fm-drop-path') || '';
      var copy = e.ctrlKey || e.altKey || dragging.volume !== toVolume;
      var paths = dragging.paths.filter(function (p) { return !(toVolume === dragging.volume && (p === toPath || parent(p) === toPath)); });
      clearDropMarks();
      if (paths.length) { transfer(paths, dragging.volume, toVolume, toPath, !copy); }
      dragging = null;
      return;
    }
    if (!state.root || !state.root.writable || state.mode !== 'folder') { return; }
    e.preventDefault();
    clearDropMarks();
    var folder = t && t.closest('[data-fm-item]') ? t.getAttribute('data-fm-drop-path') : state.path;
    dropped(e.dataTransfer).then(function (files) { if (files.length) { addUploads(files, folder); } });
  });

  // ------------------------------------------------------------------ pointer and keys

  el.list.addEventListener('click', function (e) {
    var box = e.target.closest('[data-fm-check]');
    if (box) { choose(indexOf(box.closest('[data-fm-item]')), 'toggle'); return; }
    var all = e.target.closest('[data-fm-all]');
    if (all) {
      if (all.checked) { state.entries.forEach(function (x) { state.chosen.add(x.path); }); } else { state.chosen.clear(); }
      syncChosen();
      return;
    }
    var act2 = e.target.closest('[data-fm-act]');
    if (act2) { act(act2.getAttribute('data-fm-act')); return; }
    var n = e.target.closest('[data-fm-item]');
    if (!n) { if (!e.ctrlKey && !e.metaKey && !e.shiftKey) { state.chosen.clear(); syncChosen(); } return; }
    // A touch screen has no double click: a tap opens (its check chooses).
    if (touch.matches && !e.ctrlKey && !e.metaKey && !e.shiftKey && state.mode !== 'bin') { open(state.entries[indexOf(n)]); return; }
    choose(indexOf(n), e.shiftKey ? 'range' : e.ctrlKey || e.metaKey ? 'toggle' : 'one');
  });

  el.list.addEventListener('dblclick', function (e) {
    var n = e.target.closest('[data-fm-item]');
    if (n && !e.target.closest('[data-fm-check]')) { open(state.entries[indexOf(n)]); }
  });

  fm.addEventListener('keydown', function (e) {
    if (e.target.matches && e.target.matches('input, select, textarea') && !e.target.matches('[data-fm-check], [data-fm-all]')) {
      if (e.target === el.search && e.key === 'Escape') { el.search.value = ''; search(''); }
      return;
    }
    if (e.target.closest && e.target.closest('dialog, .mat-tree, [data-fm-menu], [data-fm-menu-folder]')) { return; }
    var ctrl = e.ctrlKey || e.metaKey;
    var cols = columns();
    var i = state.focus;
    switch (e.key) {
      case 'ArrowDown': e.preventDefault(); return move(i + cols, e.shiftKey);
      case 'ArrowUp': if (e.altKey) { e.preventDefault(); return up(); } e.preventDefault(); return move(i - cols, e.shiftKey);
      case 'ArrowRight': if (cols > 1) { e.preventDefault(); return move(i + 1, e.shiftKey); } return;
      case 'ArrowLeft': if (cols > 1) { e.preventDefault(); return move(i - 1, e.shiftKey); } return;
      case 'Home': e.preventDefault(); return move(0, e.shiftKey);
      case 'End': e.preventDefault(); return move(state.entries.length - 1, e.shiftKey);
      case 'Enter': e.preventDefault(); return open(state.entries[i]);
      case ' ': if (e.target.closest('[data-fm-item]')) { e.preventDefault(); return choose(i, 'toggle'); } return;
      case 'Backspace': e.preventDefault(); return up();
      case 'Delete': e.preventDefault(); return state.mode === 'folder' || state.mode === 'search' ? (state.root && state.root.writable ? act('delete') : null) : null;
      case 'F2': e.preventDefault(); return state.root && state.root.writable ? act('rename') : null;
      case 'F5': e.preventDefault(); return reload();
      case 'Escape': state.chosen.clear(); return syncChosen();
      case 'ContextMenu': e.preventDefault(); return menuFor(items()[i], null);
      case 'F10': if (e.shiftKey) { e.preventDefault(); return menuFor(items()[i], null); } return;
    }
    if (ctrl) {
      var k = e.key.toLowerCase();
      if (k === 'a') { e.preventDefault(); return act('selectall'); }
      if (k === 'c' && chosenEntries().length) { e.preventDefault(); state.clipboard = { volume: state.volume, items: chosenEntries().map(function (x) { return x.path; }), move: false }; return say('Copied: Ctrl+V puts it into the folder you are in.'); }
      if (k === 'x' && chosenEntries().length && state.root && state.root.writable) { e.preventDefault(); state.clipboard = { volume: state.volume, items: chosenEntries().map(function (x) { return x.path; }), move: true }; return say('Cut: Ctrl+V moves it into the folder you are in.'); }
      if (k === 'v' && state.mode === 'folder' && state.root && state.root.writable) { e.preventDefault(); return paste(); }
      if (k === 'd' && state.mode === 'folder') { e.preventDefault(); return act('duplicate'); }
    }
  });

  function move(index, extend) {
    if (!state.entries.length) { return; }
    index = Math.max(0, Math.min(state.entries.length - 1, index));
    if (extend) { if (state.anchor < 0) { state.anchor = state.focus; } choose(index, 'range'); } else { setFocus(index); }
    setFocus(index);
  }

  function up() {
    if (state.mode !== 'folder') { return load(state.volume, state.path); }
    if (!state.path) { return; }
    var from = state.path;
    load(state.volume, parent(state.path)).then(function () {
      var i = state.entries.findIndex(function (x) { return x.path === from; });
      if (i >= 0) { setFocus(i); }
    });
  }

  // ------------------------------------------------------------------ menus

  function hideMenus() { el.menu.hidden = true; el.folderMenu.hidden = true; }

  function place(menu, x, y) {
    menu.hidden = false;
    var w = menu.offsetWidth;
    var h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(x, window.innerWidth - w - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(y, window.innerHeight - h - 8)) + 'px';
    var first = $('.mat-menu__item:not([hidden])', menu);
    if (first) { first.focus(); }
  }

  function menuFor(n, e) {
    if (!n) { return; }
    var index = indexOf(n);
    var entry = state.entries[index];
    if (!state.chosen.has(entry.path)) { choose(index); }
    var chosen = chosenEntries();
    var writable = state.root && state.root.writable;
    $$('[data-fm-act]', el.menu).forEach(function (b) {
      var a = b.getAttribute('data-fm-act');
      b.hidden = (b.hasAttribute('data-write') && !writable) || (b.hasAttribute('data-one') && chosen.length !== 1) || (a === 'open' && chosen.length !== 1)
        || state.mode === 'bin' || (a === 'duplicate' && state.mode !== 'folder');
    });
    if (state.mode === 'bin') { return; }
    var r = n.getBoundingClientRect();
    place(el.menu, e ? e.clientX : r.left + 24, e ? e.clientY : r.top + r.height);
  }

  fm.addEventListener('contextmenu', function (e) {
    if (e.target.closest('dialog, input, textarea')) { return; }
    var n = e.target.closest('[data-fm-item]');
    if (n) { e.preventDefault(); return menuFor(n, e); }
    if (e.target.closest('[data-fm-drop]') && state.mode === 'folder') {
      e.preventDefault();
      var writable = state.root && state.root.writable;
      $$('[data-fm-act]', el.folderMenu).forEach(function (b) { b.hidden = (b.hasAttribute('data-write') && !writable) || (b.hasAttribute('data-paste') && !state.clipboard); });
      place(el.folderMenu, e.clientX, e.clientY);
    }
  });

  [el.menu, el.folderMenu].forEach(function (menu) {
    menu.addEventListener('click', function (e) {
      var b = e.target.closest('[data-fm-act]');
      if (b) { act(b.getAttribute('data-fm-act')); }
    });
    menu.addEventListener('keydown', function (e) {
      var all = $$('.mat-menu__item:not([hidden])', menu);
      var at = all.indexOf(document.activeElement);
      if (e.key === 'ArrowDown') { e.preventDefault(); all[(at + 1) % all.length].focus(); }
      if (e.key === 'ArrowUp') { e.preventDefault(); all[(at - 1 + all.length) % all.length].focus(); }
      if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); hideMenus(); setFocus(state.focus); }
    });
  });

  document.addEventListener('pointerdown', function (e) { if (!e.target.closest('[data-fm-menu], [data-fm-menu-folder]')) { hideMenus(); } });
  window.addEventListener('blur', hideMenus);
  window.addEventListener('resize', hideMenus);

  // ------------------------------------------------------------------ the tools

  $$('[data-fm-act]', el.bulk).forEach(function (b) { b.addEventListener('click', function () { act(b.getAttribute('data-fm-act')); }); });
  $('[data-fm-newfolder]', fm).addEventListener('click', newFolder);
  $('[data-fm-upload]', fm).addEventListener('click', function () { el.file.click(); });
  $('[data-fm-refresh]', fm).addEventListener('click', reload);
  el.bin.addEventListener('click', openBin);
  el.crumbs.addEventListener('click', function (e) {
    var a = e.target.closest('[data-fm-crumb]');
    if (!a || e.ctrlKey || e.metaKey || e.button !== 0) { return; }
    e.preventDefault();
    load(state.volume, a.getAttribute('data-fm-crumb'));
  });
  $$('[data-fm-view]', fm).forEach(function (b) {
    b.addEventListener('click', function () { state.view = b.getAttribute('data-fm-view'); write('matos.files.view', state.view); render(); });
  });
  el.sort.addEventListener('change', function () { state.sort = el.sort.value; write('matos.files.sort', state.sort); render(); });
  el.dir.addEventListener('click', function () { state.desc = !state.desc; write('matos.files.desc', String(state.desc)); render(); });

  var searchTimer = 0;
  el.search.addEventListener('input', function () {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(function () { search(el.search.value); }, 350);
  });
  el.search.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); clearTimeout(searchTimer); search(el.search.value); } });

  // ------------------------------------------------------------------ the start

  function start() {
    if (!state.volume) { return; }
    load(state.volume, state.path);
    // The tree opens the volume shown (after the toolkit has set the tree up: its script starts on DOMContentLoaded too, and first).
    var first = $$('.mat-tree__item', el.tree).filter(function (i) { return i.getAttribute('data-fm-volume') === state.volume; })[0];
    if (first && window.MatUi && window.MatUi.tree) { window.MatUi.tree.expand(first); }
  }

  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', start); } else { start(); }
})();
