/* MatOS: Files, the file explorer (Pages/Files/Index.cshtml, css/files.css, docs/ARCHITECTURE.md "The file manager").
   Everything goes through /api/files (Infrastructure/FileEndpoints.cs), which goes through MatDock: MatOS never touches a file itself.
   - where you are: the start (recent folders, the volumes as places), a group of the view "Apps" (the volumes of one app), or a folder of a volume; back, forward
     and up as in an explorer (the history of the browser: the address says where, the back button of a window goes back), the path on top
   - the places at the left: Start, the views "Apps" (by compose project, the names without the project: Core/Volumes/FileGroups) and "Volumes", the favourites
     (kept in this browser); the volumes are trees of the toolkit; with nodes, the computers on top (a page each: ?node=, data-node)
   - the folder: a list (the toolkit's table, its columns sort) or icons (mat-gallery), searched below the folder, several chosen (click, Ctrl, Shift, the checks)
   - upload: dropped files and folders, or chosen ones, in parts of data-part bytes with progress; a name that is there is replaced only when asked
   - download (several or a folder as a zip), new folder, rename, copy and move (the dialog, Ctrl+C/X/V, or dragging onto a folder, a volume or the path; Ctrl
     while dragging copies), delete (into the bin of a volume of MatOS, else for good after a question), the bin (put back, delete for good, empty)
   - a preview of pictures, texts, PDFs, videos and sounds, with the one before and the next one
   - the menu of a right click (also Shift+F10 and the menu key) and the keys of an explorer; the status bar says what is there and offers what is chosen
   What may take long (between volumes, deleting a folder for good, emptying a bin) is a job: the page follows /api/jobs/{id}/log and reloads when it is done. */
(function () {
  'use strict';

  var fm = document.querySelector('[data-fm]');
  if (!fm) { return; }

  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var PART = parseInt(fm.getAttribute('data-part'), 10) || 16777216;
  var MAX = parseInt(fm.getAttribute('data-max'), 10) || 0;
  // The computer whose volumes the page shows (docs/ARCHITECTURE.md "Nodes"): '' is this machine, else the id of a node. Every call of /api/files and every
  // address of the page names it (?node=); the recent folders and the favourites are kept per computer. Copy to and Move to offer every computer that is online: to
  // another one the call names it (toNode) and MatOS carries the files there as a job.
  var COMPUTER = fm.getAttribute('data-node') || '';
  var COMPUTER_NAME = fm.getAttribute('data-node-name') || '';
  var lang = document.documentElement.lang || navigator.language || 'en';
  var touch = window.matchMedia('(pointer: coarse)');
  var narrow = window.matchMedia('(max-width: 760px)');

  var el = {
    crumbs: $('[data-fm-crumbs]', fm),
    start: $('[data-fm-start]', fm),
    recentWrap: $('[data-fm-recent-wrap]', fm),
    recent: $('[data-fm-recent]', fm),
    favsWrap: $('[data-fm-favs-wrap]', fm),
    favs: $('[data-fm-favs]', fm),
    home: $('[data-fm-home]', fm),
    back: $('[data-fm-back]', fm),
    forward: $('[data-fm-forward]', fm),
    up: $('[data-fm-up]', fm),
    side: $('[data-fm-side]', fm),
    list: $('[data-fm-list]', fm),
    drop: $('[data-fm-drop]', fm),
    empty: $('[data-fm-empty]', fm),
    emptyTitle: $('[data-fm-empty-title]', fm),
    emptyText: $('[data-fm-empty-text]', fm),
    status: $('[data-fm-status]', fm),
    search: $('[data-fm-search]', fm),
    bulk: $('[data-fm-bulk]', fm),
    count: $('[data-fm-count]', fm),
    warning: $('[data-fm-warning]', fm),
    warningText: $('[data-fm-warning-text]', fm),
    file: $('[data-fm-file]', fm),
    uploads: $('[data-fm-uploads]', fm),
    uploadList: $('[data-fm-uploadlist]', fm),
    more: $('[data-fm-more]', fm),
    menu: $('[data-fm-menu]', fm),
    folderMenu: $('[data-fm-menu-folder]', fm),
    placeMenu: $('[data-fm-menu-place]', fm),
    trees: $$('#fm-tree-apps, #fm-tree-volumes', fm),
    preview: $('#fm-preview'),
    target: $('#fm-target')
  };

  // The volumes the page drew (the places of the view "Apps"): their short names and groups, for the path.
  var places = {};
  var groupNames = {};
  $$('[data-fm-by="apps"] [data-fm-place]', fm).forEach(function (b) {
    var name = b.getAttribute('data-fm-open-volume');
    var group = b.getAttribute('data-group') || '';
    places[name] = {
      name: name,
      short: b.getAttribute('data-short') || name,
      group: group,
      groupName: b.getAttribute('data-group-name') || '',
      share: b.getAttribute('data-share') === 'true',
      writable: b.hasAttribute('data-fm-drop-volume')
    };
    if (group) { groupNames[group] = b.getAttribute('data-group-name'); }
  });

  var state = {
    place: 'start',      // start | group | folder
    group: '',           // the group shown (place group)
    by: read('matos.files.by') === 'volumes' ? 'volumes' : 'apps',
    volume: '',
    path: '',
    root: null,          // the volume shown: {name, writable, hasBin, warning, ...}
    entries: [],         // what the list shows, in its order
    mode: 'folder',      // folder | search | bin (within a volume)
    query: '',
    view: read('matos.files.view') === 'grid' ? 'grid' : 'list',
    sort: read('matos.files.sort') || 'name',
    desc: read('matos.files.desc') === 'true',
    chosen: new Set(),   // paths (bin: ids)
    anchor: -1,          // where a Shift range starts
    focus: 0,            // the item with the tab stop
    clipboard: null,     // {volume, items: [paths], move}
    loading: 0,
    trail: []            // the steps of the path drawn on top
  };

  function read(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function write(key, value) { try { localStorage.setItem(key, value); } catch (e) { /* private mode */ } }
  function readList(key) { try { var v = JSON.parse(read(key) || '[]'); return Array.isArray(v) ? v : []; } catch (e) { return []; } }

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
  function plural(n, one, many) { return n + ' ' + (n === 1 ? one : many); }

  // The name of a volume as the view shows it: without its compose project in the view "Apps".
  function volumeName(volume) { var p = places[volume]; return state.by === 'apps' && p ? p.short : volume; }
  function volumeIcon(volume) { var p = places[volume]; return p && p.share ? 'server' : 'hard-drive'; }

  function toast(message, tone) {
    if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone }); } else { say(message); }
  }

  // ------------------------------------------------------------------ talking to MatOS

  function token() { var t = $('[data-fm-token] input[name="__RequestVerificationToken"]', fm); return t ? t.value : ''; }

  // An address with the computer of the page: ?node=<id> (or &node=) on a node, unchanged on this machine.
  function onComputer(url, computer) {
    var on = computer === undefined ? COMPUTER : computer;
    return on ? url + (url.indexOf('?') >= 0 ? '&' : '?') + 'node=' + encodeURIComponent(on) : url;
  }

  // The computers of the sidebar that are online (one that is not carries its pill): the places Copy to and Move to offer.
  function computers() {
    return $$('[data-fm-computer]', fm)
      .filter(function (a) { return !a.querySelector('.mat-pill'); })
      .map(function (a) { return { id: a.getAttribute('data-fm-computer') || '', name: a.getAttribute('title') || a.textContent.trim() }; });
  }

  // A thing kept in this browser (a recent folder, a favourite) of the computer shown: one kept before there were nodes is of this machine.
  function onHere(x) { return String(x.node || '') === COMPUTER; }

  function api(method, url, body, computer) {
    var options = { method: method, credentials: 'same-origin', headers: { 'Accept': 'application/json' } };
    if (method !== 'GET') { options.headers.RequestVerificationToken = token(); }
    if (body !== undefined) { options.headers['Content-Type'] = 'application/json'; options.body = JSON.stringify(body); }
    return fetch(onComputer(url, computer), options).then(function (r) {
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

  function fileUrl(volume, path, inline) { return onComputer('/api/files/file?' + q({ volume: volume, path: path }) + (inline ? '&inline=true' : '')); }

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
          if (state.place === 'folder') { reload(); }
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

  // ------------------------------------------------------------------ where you are: the start, a group, a folder; back, forward, up

  var hist = { index: 0, max: 0 };

  function here() {
    return state.place === 'folder' ? { kind: 'folder', volume: state.volume, path: state.path }
      : state.place === 'group' ? { kind: 'group', group: state.group } : { kind: 'start' };
  }

  function urlOf(loc) {
    if (loc.kind === 'folder') { return onComputer('/Files?' + q({ volume: loc.volume }) + (loc.path ? '&' + q({ path: loc.path }) : '')); }
    if (loc.kind === 'group') { return onComputer('/Files?' + q({ app: loc.group })); }
    return onComputer('/Files');
  }

  function same(a, b) { return a.kind === b.kind && (a.volume || '') === (b.volume || '') && (a.path || '') === (b.path || '') && (a.group || '') === (b.group || ''); }

  // Goes somewhere: shows it and keeps it in the history (how: push, the default; replace; pop, from the history itself).
  function go(loc, how) {
    hideMenus();
    closeSide();
    var was = here();
    var shown = show(loc);
    if (how !== 'pop') {
      var now = here();
      try {
        if (how === 'replace' || same(was, now)) { history.replaceState({ fm: now, i: hist.index }, '', urlOf(now)); }
        else { hist.index++; hist.max = hist.index; history.pushState({ fm: now, i: hist.index }, '', urlOf(now)); }
      } catch (e) { /* in a frame of another origin */ }
    }
    syncNav();
    return shown;
  }

  function show(loc) {
    if (loc.kind === 'folder' && loc.volume) {
      state.place = 'folder';
      state.group = '';
      return load(loc.volume, loc.path || '', { remember: true });
    }
    state.place = loc.kind === 'group' && groupNames[loc.group] && state.by === 'apps' ? 'group' : 'start';
    state.group = state.place === 'group' ? loc.group : '';
    state.volume = '';
    state.path = '';
    state.root = null;
    state.entries = [];
    state.mode = 'folder';
    state.chosen.clear();
    state.query = '';
    el.search.value = '';
    ++state.loading;
    drawStart();
    return Promise.resolve();
  }

  window.addEventListener('popstate', function (e) {
    var s = e.state;
    if (!s || !s.fm) { return; }
    hist.index = s.i || 0;
    go(s.fm, 'pop');
  });

  function syncNav() {
    el.back.disabled = hist.index <= 0;
    el.forward.disabled = hist.index >= hist.max;
    el.up.disabled = state.place === 'start';
    el.home.setAttribute('aria-current', state.place === 'start' ? 'page' : 'false');
    drawFavs();
  }

  function upOf() {
    if (state.place === 'folder') {
      if (state.mode !== 'folder') { return { kind: 'folder', volume: state.volume, path: state.path }; }
      if (state.path) { return { kind: 'folder', volume: state.volume, path: parent(state.path) }; }
      var p = places[state.volume];
      return state.by === 'apps' && p && p.group ? { kind: 'group', group: p.group } : { kind: 'start' };
    }
    return { kind: 'start' };
  }

  function up() {
    if (state.place === 'start') { return; }
    var from = state.path;
    var fromVolume = state.volume;
    var inFolder = state.mode === 'folder';
    Promise.resolve(go(upOf())).then(function () {
      if (!inFolder || !from) { return; }
      var i = state.entries.findIndex(function (x) { return x.path === from; });
      if (i >= 0 && state.volume === fromVolume) { setFocus(i); }
    });
  }

  // ------------------------------------------------------------------ the start and the groups

  function drawStart() {
    el.start.hidden = false;
    el.drop.hidden = true;
    el.warning.hidden = true;
    el.bulk.hidden = true;
    applyBy();
    filterPlaces(el.search.value);
    drawCrumbs();
    syncTools();
    markTree();
    el.search.placeholder = state.place === 'group' ? 'Search in ' + groupNames[state.group] : 'Search the volumes';
    el.search.setAttribute('aria-label', el.search.placeholder);
    var shown = $$('[data-fm-by="' + state.by + '"] [data-fm-place]', el.start).filter(function (b) { return !b.closest('[hidden]'); });
    if (state.place === 'group') {
      say(groupNames[state.group] + ': ' + plural(shown.length, 'volume', 'volumes') + '.');
    } else if (state.by === 'apps') {
      var groups = $$('[data-fm-group-section]', el.start).length;
      say(plural(groups, 'group', 'groups') + ', ' + plural(Object.keys(places).length, 'volume', 'volumes') + '.');
    } else {
      say(plural(Object.keys(places).length, 'volume', 'volumes') + '.');
    }
  }

  // The view: "Apps" or "Volumes", in the sidebar and on the start.
  function applyBy() {
    $$('[data-fm-by]', fm).forEach(function (n) { n.hidden = n.getAttribute('data-fm-by') !== state.by; });
    $$('[data-fm-by-btn]', fm).forEach(function (b) { b.setAttribute('aria-pressed', b.getAttribute('data-fm-by-btn') === state.by ? 'true' : 'false'); });
    $$('[data-fm-group-section]', el.start).forEach(function (s) { s.hidden = state.place === 'group' && s.getAttribute('data-fm-group-section') !== state.group; });
    drawRecent();
  }

  // The search on the start: the places whose name (or the name of their app) has the text.
  function filterPlaces(text) {
    var t = (text || '').trim().toLowerCase();
    $$('[data-fm-place]', el.start).forEach(function (b) {
      var hay = ((b.getAttribute('data-short') || '') + ' ' + (b.getAttribute('data-fm-open-volume') || '') + ' ' + (b.getAttribute('data-group-name') || '')).toLowerCase();
      b.hidden = t.length > 0 && hay.indexOf(t) < 0;
    });
    $$('.mv-fm__group', el.start).forEach(function (s) {
      if (s === el.recentWrap) { return; }
      var any = $$('[data-fm-place]', s).some(function (b) { return !b.hidden; });
      if (state.place === 'group' && s.hasAttribute('data-fm-group-section') && s.getAttribute('data-fm-group-section') !== state.group) { s.hidden = true; return; }
      s.hidden = !any;
    });
    if (t) { el.recentWrap.hidden = true; } else { drawRecent(); }
  }

  function drawRecent() {
    var list = readList('matos.files.recent').filter(function (r) { return r && onHere(r) && places[r.volume]; }).slice(0, 8);
    el.recent.textContent = '';
    list.forEach(function (r) {
      var b = node('button', 'mv-fm__place');
      b.type = 'button';
      b.setAttribute('data-fm-open-volume', r.volume);
      b.setAttribute('data-fm-open-path', r.path || '');
      b.setAttribute('data-fm-recent-item', '');
      var ic = node('span', 'mv-fm__placeicon');
      ic.appendChild(icon(r.path ? 'folder' : volumeIcon(r.volume)));
      b.appendChild(ic);
      var text = node('span', 'mv-fm__placetext');
      text.appendChild(node('span', 'mv-fm__placename', r.path ? leaf(r.path) : volumeName(r.volume)));
      var p = places[r.volume];
      var where = (state.by === 'apps' && p.groupName ? p.groupName + ' › ' : '') + volumeName(r.volume) + (parent(r.path || '') ? ' › ' + parent(r.path).split('/').join(' › ') : '');
      text.appendChild(node('span', 'mv-fm__placemeta', r.path ? where : (state.by === 'apps' ? p.groupName : '')));
      b.appendChild(text);
      b.title = r.volume + ':/' + (r.path || '');
      el.recent.appendChild(b);
    });
    el.recentWrap.hidden = list.length === 0 || state.place !== 'start' || !!(el.search.value || '').trim();
  }

  function rememberRecent(volume, path) {
    var list = readList('matos.files.recent').filter(function (r) { return r && !(onHere(r) && r.volume === volume && (r.path || '') === path); });
    list.unshift(COMPUTER ? { volume: volume, path: path, node: COMPUTER } : { volume: volume, path: path });
    write('matos.files.recent', JSON.stringify(list.slice(0, 12)));
  }

  // ------------------------------------------------------------------ the favourites (kept in this browser, per computer)

  function allFavs() { return readList('matos.files.favs').filter(function (f) { return f && f.volume; }); }

  function favs() { return allFavs().filter(onHere); }

  function addFav(volume, path) {
    var list = allFavs();
    if (favs().some(function (f) { return f.volume === volume && (f.path || '') === path; })) { toast('It is a favourite already.', 'info'); return; }
    list.push(COMPUTER ? { volume: volume, path: path, node: COMPUTER } : { volume: volume, path: path });
    write('matos.files.favs', JSON.stringify(list.slice(-30)));
    drawFavs();
    toast((path ? leaf(path) : volumeName(volume)) + ' is a favourite now.', 'success');
  }

  // index: the place among the favourites of this computer (as drawn).
  function removeFav(index) {
    var gone = favs()[index];
    if (!gone) { return; }
    var list = allFavs().filter(function (f) { return !(onHere(f) && f.volume === gone.volume && (f.path || '') === (gone.path || '')); });
    write('matos.files.favs', JSON.stringify(list));
    drawFavs();
  }

  function drawFavs() {
    var list = favs();
    el.favs.textContent = '';
    list.forEach(function (f, i) {
      var li = node('li');
      var b = node('button', 'mv-fm__fav');
      b.type = 'button';
      b.setAttribute('data-fm-fav', i);
      b.setAttribute('data-fm-open-volume', f.volume);
      b.setAttribute('data-fm-open-path', f.path || '');
      if (places[f.volume] && places[f.volume].writable) { b.setAttribute('data-fm-drop-volume', f.volume); b.setAttribute('data-fm-drop-path', f.path || ''); }
      b.appendChild(icon(f.path ? 'folder' : volumeIcon(f.volume)));
      b.appendChild(node('span', null, f.path ? leaf(f.path) : volumeName(f.volume)));
      b.title = f.volume + ':/' + (f.path || '');
      b.setAttribute('aria-current', state.place === 'folder' && state.mode === 'folder' && state.volume === f.volume && state.path === (f.path || '') ? 'page' : 'false');
      li.appendChild(b);
      el.favs.appendChild(li);
    });
    el.favsWrap.hidden = list.length === 0;
  }

  // ------------------------------------------------------------------ reading a folder

  function load(volume, path, options) {
    var o = options || {};
    state.place = 'folder';
    state.volume = volume;
    state.path = path || '';
    state.mode = 'folder';
    if (!o.keepQuery) { state.query = ''; el.search.value = ''; }
    if (!o.keepChosen) { state.chosen.clear(); state.anchor = -1; state.focus = 0; }
    var ticket = ++state.loading;
    el.start.hidden = true;
    el.drop.hidden = false;
    el.list.setAttribute('aria-busy', 'true');
    el.search.placeholder = 'Search in ' + (state.path ? leaf(state.path) : volumeName(volume));
    el.search.setAttribute('aria-label', el.search.placeholder);
    drawCrumbs();
    markTree();
    say('Loading …');
    return api('GET', '/api/files/list?' + q({ volume: volume, path: state.path }))
      .then(function (answer) {
        if (ticket !== state.loading) { return; }
        state.root = answer.root;
        state.entries = answer.entries;
        if (o.remember) { rememberRecent(volume, state.path); }
        render();
      })
      .catch(function (error) {
        if (ticket !== state.loading) { return; }
        if (error.status === 404 && state.path) { toast(error.message, 'warning'); return go({ kind: 'folder', volume: volume, path: parent(state.path) }, 'replace'); }
        state.entries = [];
        if (window.console) { window.console.error(error); }
        render(error.message);
      })
      .catch(function (error) { if (window.console) { window.console.error(error); } say(error.message); })
      .then(function () { if (ticket === state.loading) { el.list.setAttribute('aria-busy', 'false'); } });
  }

  function reload() {
    if (state.place !== 'folder') { return drawStart(); }
    if (state.mode === 'bin') { return openBin(); }
    if (state.mode === 'search') { return search(state.query); }
    return load(state.volume, state.path, { keepChosen: true });
  }

  function search(text) {
    if (state.place !== 'folder') { filterPlaces(text); return Promise.resolve(); }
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
    if (state.place !== 'folder') { return; }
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
        syncNav();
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

  // What the toolbar and its menu offer here.
  function syncTools() {
    var inFolder = state.place === 'folder';
    var writable = inFolder && state.root ? state.root.writable : false;
    $$('[data-write]', fm).forEach(function (b) { b.hidden = !writable || state.mode === 'bin'; });
    $$('[data-in-folder]', el.more).forEach(function (b) { b.hidden = !inFolder || (b.hasAttribute('data-write') && (!writable || state.mode === 'bin')); });
    $$('[data-has-bin]', el.more).forEach(function (b) { b.hidden = !(inFolder && state.root && state.root.hasBin) || state.mode === 'bin'; });
    $$('[data-fm-view]', fm).forEach(function (b) { b.disabled = !inFolder; b.setAttribute('aria-pressed', b.getAttribute('data-fm-view') === state.view ? 'true' : 'false'); });
    $$('[data-fm-sort-key]', el.more).forEach(function (b) { b.setAttribute('aria-checked', b.getAttribute('data-fm-sort-key') === state.sort ? 'true' : 'false'); });
    $$('[data-fm-sort-desc]', el.more).forEach(function (b) { b.setAttribute('aria-checked', state.desc ? 'true' : 'false'); });
  }

  // Sorts the folder: by a heading of the list or by the menu of the toolbar (which works in the icons and on a phone too). The person's choice is kept.
  function sortBy(key, desc) {
    state.sort = key;
    state.desc = desc;
    write('matos.files.sort', state.sort);
    write('matos.files.desc', String(state.desc));
    if (state.place === 'folder') { render(); } else { syncTools(); }
  }

  function render(error, more) {
    state.entries = sorted(state.entries);
    el.start.hidden = true;
    el.drop.hidden = false;
    syncTools();
    el.warning.hidden = !(state.root && state.root.warning);
    el.warningText.textContent = state.root && state.root.warning ? state.root.warning : '';
    drawCrumbs();
    markTree();
    el.list.textContent = '';
    el.list.className = 'mv-fm__list' + (state.view === 'grid' ? ' mv-fm__list--grid' : '');

    if (error || state.entries.length === 0) {
      el.empty.hidden = false;
      var writable = state.root ? state.root.writable : false;
      el.emptyTitle.textContent = error ? 'This could not be read' : state.mode === 'search' ? 'Nothing found' : state.mode === 'bin' ? 'The bin is empty' : 'This folder is empty';
      el.emptyText.textContent = error || (state.mode === 'search' ? 'Nothing below this folder has “' + state.query + '” in its name.'
        : state.mode === 'bin' ? 'What you delete in this volume waits here until you empty the bin.'
        : writable ? 'Drop files here, or upload them.' : 'There is nothing here.');
      if (state.mode === 'bin') { drawBinBar(); }
    } else {
      el.empty.hidden = true;
      if (state.mode === 'bin') { drawBinBar(); }
      (state.view === 'grid' ? drawGrid : drawTable)();
    }

    if (!error) { say(summary(more)); }
    syncChosen();
  }

  function summary(more) {
    var folders = state.entries.filter(function (e) { return e.folder; }).length;
    var files = state.entries.length - folders;
    var total = state.entries.reduce(function (s, e) { return s + (e.folder ? 0 : e.size); }, 0);
    return (state.mode === 'search' ? 'Found: ' : state.mode === 'bin' ? 'In the bin: ' : '') + plural(folders, 'folder', 'folders') + ', ' + plural(files, 'file', 'files')
      + (files ? ' (' + size(total) + ')' : '') + (more ? '. There are more: search for more of the name.' : '.');
  }

  // The path on top: Apps (or Volumes), the app, the volume, its folders; every step but the last a link (and a place to drop onto).
  function drawCrumbs() {
    var trail = [{ text: state.by === 'apps' ? 'Apps' : 'Volumes', icon: state.by === 'apps' ? 'apps' : 'hard-drive', loc: { kind: 'start' } }];
    // On a node the path starts with its name, as an explorer names the computer.
    if (COMPUTER_NAME) { trail.unshift({ text: COMPUTER_NAME, icon: 'server', loc: { kind: 'start' }, computer: true }); }
    if (state.place === 'group') { trail.push({ text: groupNames[state.group], loc: { kind: 'group', group: state.group } }); }
    if (state.place === 'folder') {
      var p = places[state.volume];
      if (state.by === 'apps' && p && p.group) { trail.push({ text: p.groupName, loc: { kind: 'group', group: p.group } }); }
      trail.push({ text: volumeName(state.volume), icon: volumeIcon(state.volume), loc: { kind: 'folder', volume: state.volume, path: '' }, drop: true });
      if (state.path) {
        var acc = '';
        state.path.split('/').forEach(function (s) { acc = join(acc, s); trail.push({ text: s, loc: { kind: 'folder', volume: state.volume, path: acc }, drop: true }); });
      }
      if (state.mode !== 'folder') { trail.push({ text: state.mode === 'bin' ? 'Bin' : 'Search: ' + state.query }); }
    }
    state.trail = trail;
    el.crumbs.textContent = '';
    trail.forEach(function (step, i) {
      var li = node('li');
      var last = i === trail.length - 1;
      var n;
      if (last || !step.loc) {
        n = node('span');
        if (last) { li.setAttribute('aria-current', 'page'); }
      } else {
        n = node('a');
        n.href = urlOf(step.loc);
        n.setAttribute('data-fm-crumb', i);
        if (step.drop && places[state.volume] && places[state.volume].writable) {
          n.setAttribute('data-fm-drop-volume', state.volume);
          n.setAttribute('data-fm-drop-path', step.loc.path);
        }
      }
      if (step.icon) { n.appendChild(icon(step.icon)); }
      n.appendChild(node('span', null, step.text));
      n.title = step.text;
      li.appendChild(n);
      el.crumbs.appendChild(li);
    });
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

  // A heading of the list that sorts it: a click sorts by it, a second click turns the order round.
  function sortHead(text, key, cls) {
    var th = node('th', cls);
    th.scope = 'col';
    if (state.mode === 'bin' || (key === 'kind' && state.mode === 'search')) { th.textContent = text; return th; }
    var b = node('button', 'mv-fm__sortbtn');
    b.type = 'button';
    b.setAttribute('data-fm-sortby', key);
    b.appendChild(node('span', null, text));
    if (state.sort === key) {
      b.appendChild(icon(state.desc ? 'arrow-down' : 'arrow-up'));
      th.setAttribute('aria-sort', state.desc ? 'descending' : 'ascending');
    }
    b.setAttribute('aria-label', 'Sort by ' + text.toLowerCase());
    th.appendChild(b);
    return th;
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
    hr.appendChild(sortHead('Name', 'name', ''));
    hr.appendChild(sortHead(state.mode === 'bin' ? 'Deleted' : 'Modified', 'modified', 'mat-hide-sm'));
    hr.appendChild(sortHead(state.mode === 'search' ? 'Folder' : state.mode === 'bin' ? 'From' : 'Type', 'kind', 'mat-hide-sm'));
    hr.appendChild(sortHead('Size', 'size', 'mat-num'));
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
      changed.setAttribute('data-label', state.mode === 'bin' ? 'Deleted' : 'Modified');
      tr.appendChild(changed);
      var third = node('td', 'mat-hide-sm mat-muted', state.mode === 'search' ? (parent(entry.path) || '/') : state.mode === 'bin' ? (parent(entry.origin) || '/') : entry.folder ? 'Folder' : kindOf(entry).slice(1).toUpperCase() || 'File');
      third.setAttribute('data-label', state.mode === 'search' ? 'Folder' : state.mode === 'bin' ? 'From' : 'Type');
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
    back.addEventListener('click', function () { load(state.volume, state.path); syncNav(); });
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
      if (entry.folder && state.root && state.root.writable) { n.setAttribute('data-fm-drop-volume', state.volume); n.setAttribute('data-fm-drop-path', entry.path); }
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
      var on = !!entry && state.chosen.has(entry.path);
      n.setAttribute('aria-selected', on ? 'true' : 'false');
      n.classList.toggle('is-selected', on);
      var box = $('[data-fm-check]', n);
      if (box) { box.checked = on; }
    });
    var all = $('[data-fm-all]', el.list);
    if (all) { all.checked = count > 0 && count === state.entries.length; all.indeterminate = count > 0 && count < state.entries.length; }
    el.bulk.hidden = count === 0 || state.mode === 'bin' || state.place !== 'folder';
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
    if (entry.folder) { return go({ kind: 'folder', volume: state.volume, path: entry.path }); }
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

  var menuPlace = null; // the volume (or favourite) a menu of a place was opened for: {volume, path, fav}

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
      case 'fav': return chosen[0] && chosen[0].folder && addFav(state.volume, chosen[0].path);
      case 'favhere': return state.place === 'folder' && addFav(state.volume, state.path);
      case 'delete': return remove(chosen);
      case 'clear': state.chosen.clear(); return syncChosen();
      case 'newfolder': return newFolder();
      case 'upload': return el.file.click();
      case 'paste': return paste();
      case 'selectall': state.entries.forEach(function (e) { state.chosen.add(e.path); }); return syncChosen();
      case 'refresh': return reload();
      case 'bin': return openBin();
      case 'props': return state.volume && (location.href = onComputer('/Volumes/Details?' + q({ name: state.volume })));
      case 'restore': return restore(chosen);
      case 'emptybin': return emptyBin();
      case 'placeopen': return menuPlace && go({ kind: 'folder', volume: menuPlace.volume, path: menuPlace.path || '' });
      case 'placefav': return menuPlace && addFav(menuPlace.volume, menuPlace.path || '');
      case 'unfav': return menuPlace && menuPlace.fav >= 0 && removeFav(menuPlace.fav);
      case 'placeprops': return menuPlace && (location.href = onComputer('/Volumes/Details?' + q({ name: menuPlace.volume })));
      case 'placeassign': return menuPlace && (location.href = onComputer('/Volumes/Assign?' + q({ name: menuPlace.volume })));
    }
  }

  function download(chosen) {
    if (!chosen.length) { return; }
    var url = chosen.length === 1 && !chosen[0].folder
      ? fileUrl(state.volume, chosen[0].path, false)
      : onComputer('/api/files/zip?' + q({ volume: state.volume, path: chosen.map(function (e) { return e.path; }) }));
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
    if (state.place !== 'folder' || !state.root || !state.root.writable) { return; }
    ask('The name of the new folder', '', 'Make it').then(function (name) {
      if (!name) { return; }
      api('POST', '/api/files/folder', { volume: state.volume, folder: state.path, name: name.trim() })
        .then(function () { toast('The folder ' + name.trim() + ' was made.', 'success'); return load(state.volume, state.path); })
        .then(function () {
          var i = state.entries.findIndex(function (e) { return e.name === name.trim(); });
          if (i >= 0) { choose(i); setFocus(i); }
        })
        .catch(fail);
    });
  }

  function rename(entry) {
    ask('The new name of ' + entry.name, entry.name, 'Rename').then(function (name) {
      if (!name || name.trim() === entry.name) { return; }
      api('POST', '/api/files/rename', { volume: state.volume, path: entry.path, name: name.trim() })
        .then(function () { toast(entry.name + ' is called ' + name.trim() + ' now.', 'success'); state.chosen.clear(); reload(); })
        .catch(fail);
    });
  }

  function remove(chosen) {
    if (!chosen.length) { return; }
    var names = chosen.length === 1 ? '“' + chosen[0].name + '”' : chosen.length + ' items';
    var bin = state.root && state.root.hasBin;
    var go2 = bin ? Promise.resolve(true)
      : confirmIt('Delete ' + names + ' for good? ' + (state.root && state.root.app ? 'The volume belongs to ' + state.root.app + ', which may stop working. ' : '') + 'This cannot be undone.', 'Delete for good', true);
    go2.then(function (yes) {
      if (!yes) { return; }
      api('POST', '/api/files/delete', { volume: state.volume, paths: chosen.map(function (e) { return e.path; }), forever: false })
        .then(function (answer) {
          if (answer.job) { return follow(answer.job, 'Deleting ' + names); }
          if (!problems(answer, 'Deleted')) { toast(answer.bin ? names + ' went to the bin.' : names + ' deleted.', 'success'); }
          state.chosen.clear();
          reload();
        })
        .catch(fail);
    });
  }

  function restore(chosen) {
    if (!chosen.length) { toast('Choose what to put back.', 'info'); return; }
    api('POST', '/api/files/bin/restore', { volume: state.volume, ids: chosen.map(function (e) { return e.id; }) })
      .then(function (answer) { if (!problems(answer, 'Put back')) { toast((chosen.length === 1 ? chosen[0].name + ' is' : chosen.length + ' items are') + ' back.', 'success'); } openBin(); })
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

  function transfer(paths, fromVolume, toVolume, toFolder, move, toComputer) {
    var what = (move ? 'Moving ' : 'Copying ') + (paths.length === 1 ? leaf(paths[0]) : paths.length + ' items');
    var body = { items: paths.map(function (p) { return { volume: fromVolume, path: p }; }), toVolume: toVolume, toFolder: toFolder, move: move };
    // Another computer: named by its id, this machine by 0 (docs/ARCHITECTURE.md "The file manager").
    if (toComputer !== undefined && toComputer !== COMPUTER) { body.toNode = toComputer || '0'; }
    return api('POST', '/api/files/transfer', body)
      .then(function (answer) {
        if (answer.job) { return follow(answer.job, what); }
        if (!problems(answer, move ? 'Moved' : 'Copied')) { toast(what.replace('Moving', 'Moved').replace('Copying', 'Copied') + '.', 'success'); }
        state.chosen.clear();
        reload();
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

  function treeItem(volume, path, name, share, lazy, computer) {
    var li = node('li', 'mat-tree__item');
    var on = computer === undefined ? COMPUTER : computer;
    if (lazy) { li.setAttribute('data-lazy', ''); }
    li.setAttribute('data-value', on + '\u0000' + volume + '\u0000' + path);
    li.setAttribute('data-fm-volume', volume);
    li.setAttribute('data-fm-path', path);
    li.setAttribute('data-fm-on', on);
    var row = node('div', 'mat-tree__row');
    var ico = node('span', 'mat-tree__icon' + (path ? ' mat-tree__icon--folder' : ''));
    if (path) { ico.appendChild(icon('folder')); ico.appendChild(icon('folder-open')); } else { ico.appendChild(icon(share ? 'server' : 'hard-drive')); }
    row.appendChild(ico);
    row.appendChild(node('span', 'mat-tree__label', name));
    if (!path && name !== volume) { row.title = volume; }
    li.appendChild(row);
    return li;
  }

  function folderChildren(volume, path, computer) {
    return api('GET', '/api/files/list?' + q({ volume: volume, path: path }), undefined, computer).then(function (answer) {
      var frag = document.createElement('div');
      answer.entries.filter(function (e) { return e.folder; }).forEach(function (e) { frag.appendChild(treeItem(volume, e.path, e.name, false, true, computer)); });
      return frag.innerHTML;
    });
  }

  // A computer of the dialog (with nodes): its volumes that can be written are its children.
  function computerItem(c) {
    var li = node('li', 'mat-tree__item');
    li.setAttribute('data-lazy', '');
    li.setAttribute('data-value', 'computer\u0000' + c.id);
    li.setAttribute('data-fm-computer-item', c.id);
    var row = node('div', 'mat-tree__row');
    var ico = node('span', 'mat-tree__icon');
    ico.appendChild(icon('server'));
    row.appendChild(ico);
    row.appendChild(node('span', 'mat-tree__label', c.name));
    li.appendChild(row);
    return li;
  }

  // The volumes of a computer for the dialog: those that can be written; on the computer shown with the names of the view (its app first).
  function volumeItems(roots, computer) {
    return roots.filter(function (r) { return r.writable; })
      .map(function (r) {
        var p = computer === COMPUTER ? places[r.name] : null;
        var label = p && state.by === 'apps' && p.groupName ? p.groupName + ' \u203a ' + p.short : (r.app && r.shortName && r.shortName !== r.name ? r.app + ' \u203a ' + r.shortName : r.name);
        return { root: r, label: label };
      })
      .sort(function (a, b) { return a.label.localeCompare(b.label, lang, { numeric: true, sensitivity: 'base' }); })
      .map(function (x) { return treeItem(x.root.name, '', x.label, x.root.share, true, computer); });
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
    // With nodes every computer that is online is a place (the one shown first, open); else the volumes of this machine. A volume of the dialog says whose it is:
    // two apps may each have a "data" (the view Apps), so its app comes first; the whole name is its tip.
    var all = computers();
    if (all.length > 1) {
      all.sort(function (a, b) { return (a.id === COMPUTER ? 0 : 1) - (b.id === COMPUTER ? 0 : 1); })
        .forEach(function (c) { target.tree.appendChild(computerItem(c)); });
      if (window.MatUi && window.MatUi.tree) { window.MatUi.tree.init(target.tree.parentNode); }
      return void el.target.showModal();
    }
    api('GET', '/api/files/roots').then(function (roots) {
      volumeItems(roots, COMPUTER).forEach(function (li) { target.tree.appendChild(li); });
      if (window.MatUi && window.MatUi.tree) { window.MatUi.tree.init(target.tree.parentNode); }
    }).catch(fail);
    el.target.showModal();
  }

  target.tree.addEventListener('mat:tree-load', function (e) {
    var it = e.detail.item;
    if (it.hasAttribute('data-fm-computer-item')) {
      var computer = it.getAttribute('data-fm-computer-item');
      api('GET', '/api/files/roots', undefined, computer)
        .then(function (roots) {
          var frag = document.createElement('div');
          volumeItems(roots, computer).forEach(function (li) { frag.appendChild(li); });
          window.MatUi.tree.setChildren(it, frag.innerHTML || null);
        })
        .catch(function () { window.MatUi.tree.setChildren(it, null); });
      return;
    }
    folderChildren(it.getAttribute('data-fm-volume'), it.getAttribute('data-fm-path'), it.getAttribute('data-fm-on') || '')
      .then(function (html) { window.MatUi.tree.setChildren(it, html); })
      .catch(function () { window.MatUi.tree.setChildren(it, null); });
  });
  target.tree.addEventListener('mat:tree-select', function (e) {
    e.stopPropagation();
    var it = e.detail.item;
    // A computer is no folder: its volumes are.
    if (it.hasAttribute('data-fm-computer-item')) { target.chosen = null; target.ok.disabled = true; return; }
    target.chosen = { volume: it.getAttribute('data-fm-volume'), path: it.getAttribute('data-fm-path'), on: it.getAttribute('data-fm-on') || '' };
    target.ok.disabled = false;
  });
  target.ok.addEventListener('click', function () {
    if (!target.chosen) { return; }
    el.target.close();
    transfer(target.entries.map(function (x) { return x.path; }), state.volume, target.chosen.volume, target.chosen.path, target.move, target.chosen.on);
  });

  // ------------------------------------------------------------------ the places at the left

  // An item of the sidebar opens its volume (at its top) or its group, unless that is where you are.
  function openTreeItem(it) {
    var volume = it.getAttribute('data-fm-volume');
    if (volume) {
      if (volume !== state.volume || state.path !== '' || state.mode !== 'folder' || state.place !== 'folder') { go({ kind: 'folder', volume: volume, path: '' }); }
      return;
    }
    var group = it.getAttribute('data-fm-group');
    if (group && (state.place !== 'group' || state.group !== group)) { go({ kind: 'group', group: group }); }
  }

  el.trees.forEach(function (tree) {
    tree.addEventListener('mat:tree-select', function (e) { openTreeItem(e.detail.item); });
    // The tree does not choose an item that is chosen already (the volume you are in, deeper in it): a click on it still goes to its top.
    tree.addEventListener('click', function (e) {
      var row = e.target.closest('.mat-tree__row');
      var it = row && row.closest('.mat-tree__item');
      if (!it || e.target.closest('.mat-tree__toggle')) { return; }
      setTimeout(function () { openTreeItem(it); }, 0);
    });
  });

  // The item of the sidebar of where you are: chosen, and its group open.
  function markTree() {
    el.trees.forEach(function (tree) {
      var wanted = $$('.mat-tree__item', tree).filter(function (i) {
        return state.place === 'folder' ? i.getAttribute('data-fm-volume') === state.volume : state.place === 'group' ? i.getAttribute('data-fm-group') === state.group : false;
      })[0];
      $$('.mat-tree__item[aria-selected="true"]', tree).forEach(function (i) { if (i !== wanted) { i.setAttribute('aria-selected', 'false'); } });
      if (wanted) {
        wanted.setAttribute('aria-selected', 'true');
        var group = wanted.parentElement && wanted.parentElement.closest('.mat-tree__item');
        if (group && group.getAttribute('aria-expanded') === 'false' && window.MatUi && window.MatUi.tree) { window.MatUi.tree.expand(group); }
      }
    });
  }

  function closeSide() {
    fm.classList.remove('is-side-open');
    el.side.setAttribute('aria-expanded', 'false');
  }

  el.side.addEventListener('click', function () {
    var open2 = fm.classList.toggle('is-side-open');
    this.setAttribute('aria-expanded', open2 ? 'true' : 'false');
    if (open2) { var first = $('.mv-fm__home', fm); if (first) { first.focus(); } }
  });

  el.home.addEventListener('click', function () { go({ kind: 'start' }); });

  $$('[data-fm-by-btn]', fm).forEach(function (b) {
    b.addEventListener('click', function () {
      state.by = b.getAttribute('data-fm-by-btn');
      write('matos.files.by', state.by);
      if (state.place === 'group' && state.by !== 'apps') { go({ kind: 'start' }, 'replace'); return; }
      if (state.place === 'folder') { applyBy(); drawCrumbs(); markTree(); drawFavs(); } else { drawStart(); drawFavs(); }
    });
  });

  // A place (a volume, a recent folder, a favourite) opens with a click.
  fm.addEventListener('click', function (e) {
    var p = e.target.closest('[data-fm-open-volume]');
    if (!p || e.button !== 0) { return; }
    go({ kind: 'folder', volume: p.getAttribute('data-fm-open-volume'), path: p.getAttribute('data-fm-open-path') || '' });
  });

  // ------------------------------------------------------------------ uploads

  var queue = [];
  var uploading = false;

  function addUploads(files, folder) {
    files.forEach(function (f) {
      if (MAX && f.file.size > MAX) { toast(f.file.name + ' is larger than ' + size(MAX) + ' and is not uploaded.', 'warning'); return; }
      queue.push({ file: f.file, volume: state.volume, base: folder, path: join(folder, f.relative || f.file.name), row: uploadRow(f.relative || f.file.name) });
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
    upload(job, false).then(function () {
      uploading = false;
      if (state.place === 'folder' && state.mode === 'folder' && job.volume === state.volume && parent(job.path) === state.path) { reload(); }
      next();
    });
  }

  function makeFolders(job) {
    // A dropped folder: its folders are made first (one by one, those that are there already are fine).
    var rel = job.path.slice(job.base ? job.base.length + 1 : 0).split('/');
    rel.pop();
    if (!rel.length) { return Promise.resolve(); }
    var chain = Promise.resolve();
    var acc = job.base;
    rel.forEach(function (segment) {
      var folder = acc;
      acc = join(acc, segment);
      chain = chain.then(function () { return api('POST', '/api/files/folder', { volume: job.volume, folder: folder, name: segment }).catch(function () { /* there already */ }); });
    });
    return chain;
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
      xhr.open('PUT', onComputer('/api/files/upload?' + q({ volume: job.volume, path: job.path, offset: offset, total: total, overwrite: overwrite ? 'true' : 'false' })));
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
    } else if (files && state.place === 'folder' && state.root && state.root.writable && state.mode === 'folder') {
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
    if (state.place !== 'folder' || !state.root || !state.root.writable || state.mode !== 'folder') { return; }
    e.preventDefault();
    clearDropMarks();
    var folder = t && t.closest('[data-fm-item]') ? t.getAttribute('data-fm-drop-path') : state.path;
    dropped(e.dataTransfer).then(function (files) { if (files.length) { addUploads(files, folder); } });
  });

  // ------------------------------------------------------------------ pointer and keys

  el.list.addEventListener('click', function (e) {
    var sortBtn = e.target.closest('[data-fm-sortby]');
    if (sortBtn) {
      var key = sortBtn.getAttribute('data-fm-sortby');
      sortBy(key, state.sort === key ? !state.desc : false);
      var again = $('[data-fm-sortby="' + key + '"]', el.list);
      if (again) { again.focus(); }
      return;
    }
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

  // A click into the empty space of the folder chooses nothing.
  el.drop.addEventListener('click', function (e) {
    if (e.target === el.drop || e.target === el.empty) { state.chosen.clear(); syncChosen(); }
  });

  fm.addEventListener('keydown', function (e) {
    // Back, forward and up work everywhere but in a field and a dialog.
    var inField = e.target.matches && e.target.matches('input, select, textarea') && !e.target.matches('[data-fm-check], [data-fm-all]');
    if (e.altKey && !inField && !(e.target.closest && e.target.closest('dialog'))) {
      if (e.key === 'ArrowLeft') { e.preventDefault(); if (!el.back.disabled) { history.back(); } return; }
      if (e.key === 'ArrowRight') { e.preventDefault(); if (!el.forward.disabled) { history.forward(); } return; }
      if (e.key === 'ArrowUp') { e.preventDefault(); up(); return; }
    }
    if (inField) {
      if (e.target === el.search && e.key === 'Escape') { el.search.value = ''; search(''); }
      return;
    }
    if (e.key === 'Escape' && fm.classList.contains('is-side-open')) { closeSide(); el.side.focus(); return; }
    if (e.target.closest && e.target.closest('dialog, .mat-tree, .mat-menu, .mv-fm__side, .mv-fm__bar, .mv-fm__status')) { return; }
    if (state.place !== 'folder') {
      if (e.key === 'Backspace') { e.preventDefault(); up(); }
      return;
    }
    var ctrl = e.ctrlKey || e.metaKey;
    var cols = columns();
    var i = state.focus;
    switch (e.key) {
      case 'ArrowDown': e.preventDefault(); return move(i + cols, e.shiftKey);
      case 'ArrowUp': e.preventDefault(); return move(i - cols, e.shiftKey);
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

  // F5 reloads the folder wherever the focus is in the explorer (not the whole page).
  document.addEventListener('keydown', function (e) {
    if (e.key === 'F5' && !e.ctrlKey && fm.contains(document.activeElement) && !(e.target.closest && e.target.closest('dialog'))) { e.preventDefault(); reload(); }
  });

  function move(index, extend) {
    if (!state.entries.length) { return; }
    index = Math.max(0, Math.min(state.entries.length - 1, index));
    if (extend) { if (state.anchor < 0) { state.anchor = state.focus; } choose(index, 'range'); } else { setFocus(index); }
    setFocus(index);
  }

  // ------------------------------------------------------------------ menus

  function hideMenus() { el.menu.hidden = true; el.folderMenu.hidden = true; el.placeMenu.hidden = true; }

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
        || (b.hasAttribute('data-folder') && !(chosen[0] && chosen[0].folder))
        || state.mode === 'bin' || (a === 'duplicate' && state.mode !== 'folder');
    });
    if (state.mode === 'bin') { return; }
    hideMenus();
    var r = n.getBoundingClientRect();
    place(el.menu, e ? e.clientX : r.left + 24, e ? e.clientY : r.top + r.height);
  }

  function placeMenuFor(n, e) {
    var fav = n.hasAttribute('data-fm-fav') ? +n.getAttribute('data-fm-fav') : -1;
    menuPlace = { volume: n.getAttribute('data-fm-open-volume') || n.getAttribute('data-fm-volume'), path: n.getAttribute('data-fm-open-path') || '', fav: fav };
    if (!menuPlace.volume) { return; }
    $$('[data-not-fav]', el.placeMenu).forEach(function (b) { b.hidden = fav >= 0 || (b.getAttribute('data-fm-act') !== 'placefav' && !!menuPlace.path); });
    $$('[data-fav-only]', el.placeMenu).forEach(function (b) { b.hidden = fav < 0; });
    hideMenus();
    var r = n.getBoundingClientRect();
    place(el.placeMenu, e ? e.clientX : r.left + 24, e ? e.clientY : r.top + r.height);
  }

  fm.addEventListener('contextmenu', function (e) {
    if (e.target.closest('dialog, input, textarea')) { return; }
    var p = e.target.closest('[data-fm-open-volume], .mat-tree__item[data-fm-volume]');
    if (p && !p.closest('[data-fm-target-tree]')) { e.preventDefault(); return placeMenuFor(p, e); }
    var n = e.target.closest('[data-fm-item]');
    if (n) { e.preventDefault(); return menuFor(n, e); }
    if (e.target.closest('[data-fm-drop]') && state.place === 'folder' && state.mode === 'folder') {
      e.preventDefault();
      var writable = state.root && state.root.writable;
      $$('[data-fm-act]', el.folderMenu).forEach(function (b) { b.hidden = (b.hasAttribute('data-write') && !writable) || (b.hasAttribute('data-paste') && !state.clipboard); });
      hideMenus();
      place(el.folderMenu, e.clientX, e.clientY);
    }
  });

  [el.menu, el.folderMenu, el.placeMenu, el.more].forEach(function (menu) {
    menu.addEventListener('click', function (e) {
      var b = e.target.closest('[data-fm-act]');
      if (b) { act(b.getAttribute('data-fm-act')); return; }
      var key = e.target.closest('[data-fm-sort-key]');
      if (key) { sortBy(key.getAttribute('data-fm-sort-key'), state.desc); return; }
      if (e.target.closest('[data-fm-sort-desc]')) { sortBy(state.sort, !state.desc); }
    });
    if (menu === el.more) { return; }
    menu.addEventListener('keydown', function (e) {
      var all = $$('.mat-menu__item:not([hidden])', menu);
      var at = all.indexOf(document.activeElement);
      if (e.key === 'ArrowDown') { e.preventDefault(); all[(at + 1) % all.length].focus(); }
      if (e.key === 'ArrowUp') { e.preventDefault(); all[(at - 1 + all.length) % all.length].focus(); }
      if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); hideMenus(); if (state.place === 'folder') { setFocus(state.focus); } }
    });
  });

  // The menu of the toolbar shows only what can be done here (the toolkit opens it after this click).
  $('[data-menu-toggle="fm-more"]', fm).addEventListener('click', function () { hideMenus(); syncTools(); });

  document.addEventListener('pointerdown', function (e) { if (!e.target.closest('[data-fm-menu], [data-fm-menu-folder], [data-fm-menu-place]')) { hideMenus(); } });
  window.addEventListener('blur', hideMenus);
  window.addEventListener('resize', hideMenus);

  // ------------------------------------------------------------------ the tools

  $$('[data-fm-act]', el.bulk).forEach(function (b) { b.addEventListener('click', function () { act(b.getAttribute('data-fm-act')); }); });
  $('[data-fm-newfolder]', fm).addEventListener('click', newFolder);
  $('[data-fm-upload]', fm).addEventListener('click', function () { el.file.click(); });
  el.back.addEventListener('click', function () { if (hist.index > 0) { history.back(); } });
  el.forward.addEventListener('click', function () { if (hist.index < hist.max) { history.forward(); } });
  el.up.addEventListener('click', up);
  el.crumbs.addEventListener('click', function (e) {
    var a = e.target.closest('[data-fm-crumb]');
    if (!a || e.ctrlKey || e.metaKey || e.button !== 0) { return; }
    e.preventDefault();
    var stepAt = state.trail[+a.getAttribute('data-fm-crumb')];
    if (stepAt && stepAt.loc) { go(stepAt.loc); }
  });
  $$('[data-fm-view]', fm).forEach(function (b) {
    b.addEventListener('click', function () { state.view = b.getAttribute('data-fm-view'); write('matos.files.view', state.view); if (state.place === 'folder') { render(); } });
  });

  var searchTimer = 0;
  el.search.addEventListener('input', function () {
    clearTimeout(searchTimer);
    if (state.place !== 'folder') { filterPlaces(el.search.value); return; }
    searchTimer = setTimeout(function () { search(el.search.value); }, 350);
  });
  el.search.addEventListener('keydown', function (e) {
    if (e.key !== 'Enter') { return; }
    e.preventDefault();
    clearTimeout(searchTimer);
    if (state.place !== 'folder') {
      // Enter opens the first volume that is left.
      var first = $$('[data-fm-by="' + state.by + '"] [data-fm-place]', el.start).filter(function (b) { return !b.hidden && !b.closest('[hidden]'); })[0];
      if (first) { first.click(); }
      return;
    }
    search(el.search.value);
  });

  narrow.addEventListener('change', closeSide);

  // ------------------------------------------------------------------ the start

  function start() {
    var volume = fm.getAttribute('data-volume') || '';
    var group = fm.getAttribute('data-group') || '';
    var loc = volume ? { kind: 'folder', volume: volume, path: fm.getAttribute('data-path') || '' } : group ? { kind: 'group', group: group } : { kind: 'start' };
    if (history.state && history.state.fm) { hist.index = history.state.i || 0; hist.max = hist.index; }
    go(loc, 'replace');
  }

  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', start); } else { start(); }
})();
