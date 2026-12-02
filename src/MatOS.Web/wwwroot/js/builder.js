/* The App Builder (Pages/Builder): the live card of the conversation ([data-builder-live]) asks /api/builder/{id}/live about once a second and shows the AI at
   work: the step it is on, the words of an answer as they come, the summary and the files of a version as they are written. The page is read again when the
   work starts (so the log of its job is there) and when it ends (so the new version or the answer appears). The log itself is matos.js's job viewer. */
(function () {
  'use strict';

  var live = document.querySelector('[data-builder-live]');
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

  function reload() {
    if (reloading) { return; }
    reloading = true;
    // Back to the conversation's live part with a plain GET: a page that came from a form (?handler=...) is never sent again.
    var u = new URL(location.href);
    u.searchParams.delete('handler');
    u.hash = 'live';
    if (u.pathname + u.search === location.pathname + location.search) {
      location.hash = 'live';
      location.reload();
    } else {
      location.replace(u.toString());
    }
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
      lastReply = d.reply || '';
      text.hidden = lastReply.length === 0;
      var atBottom = text.scrollHeight - text.scrollTop - text.clientHeight < 40;
      text.textContent = lastReply;
      if (atBottom) { text.scrollTop = text.scrollHeight; }
    }

    var list = (d.files || []).map(function (f) { return f.path + '|' + f.lines + '|' + f.done; }).join('\n');
    if (list !== lastFiles) {
      lastFiles = list;
      files.hidden = !d.files || d.files.length === 0;
      files.textContent = '';
      (d.files || []).forEach(function (f) {
        var li = document.createElement('li');
        li.className = 'mv-live__file' + (f.done ? '' : ' is-writing');
        var path = document.createElement('span');
        path.className = 'mat-mono';
        path.textContent = f.path;
        var lines = document.createElement('span');
        lines.className = 'mat-muted';
        lines.textContent = f.done ? f.lines + ' lines' : 'writing … ' + f.lines;
        li.appendChild(path);
        li.appendChild(lines);
        files.appendChild(li);
      });
    }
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

  if (location.hash === '#live') { live.scrollIntoView({ block: 'center' }); }
  tick();
})();
