/* MatOS: where an app keeps its data (Pages/Shared/_DataFolders.cshtml, _NewShareDialog.cshtml), on the install form and the page Data folders.
   - "A new network share…" in a list of volumes opens the dialog; the share is tested and made (POST /Volumes/Edit?handler=Quick), then it is put into every
     list of volumes of the page and chosen in the one that asked.
   - The further folders: a row is added (a copy of the last one, empty) and removed; the names Mounts[i].X are numbered again.
   - The install form: another computer in "Where it runs" draws the form again with its volumes (the button Show its volumes, pressed here, hidden with the script).
   Without this script the page still works: the choice of a new share then says to make it on the page Volumes first, and one empty row is offered. */
(function () {
  'use strict';

  var NEW_SHARE = '+new-share';
  var NEW_FOLDER = '+new-folder';
  var isNew = function (value) { return value === NEW_SHARE || value === NEW_FOLDER; };
  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };

  // ---- a new network share
  var dialog = $('[data-new-share]');
  var asking = null; // the list that asked for a new share
  var previous = new WeakMap();

  function remember(select) { previous.set(select, isNew(select.value) ? '' : select.value); }

  $$('[data-volume-select]').forEach(remember);

  document.addEventListener('focusin', function (e) {
    if (e.target.matches && e.target.matches('[data-volume-select]')) { remember(e.target); }
  });

  document.addEventListener('change', function (e) {
    var select = e.target;
    if (!select.matches || !select.matches('[data-volume-select]')) { return; }
    if (!isNew(select.value)) { remember(select); return; }
    var folder = select.value === NEW_FOLDER;
    select.value = previous.get(select) || '';
    if (!dialog) { return; }
    asking = select;
    var form = $('[data-new-share-form]', dialog);
    form.reset();
    // One form for both: a share (SMB or NFS) or a folder of this machine, whichever was asked for, the other kinds still a choice in it.
    var kind = $('#ns-kind', dialog);
    kind.value = folder ? 'Folder' : 'Smb';
    kind.dispatchEvent(new Event('change', { bubbles: true }));
    $('[data-new-share-title]', dialog).textContent = folder ? (dialog.getAttribute('data-folder-title') || 'A folder of this machine') : 'A new network share';
    $('#ns-host', dialog).required = !folder;
    $('#ns-path', dialog).required = folder;
    $('#ns-path', dialog).placeholder = folder ? '/srv/photos' : 'family/2026 (SMB) or /srv/photos (NFS)';
    showError(null);
    dialog.showModal();
    var first = $('#ns-name', dialog);
    if (first) { first.focus(); }
  });

  function showError(message) {
    if (!dialog) { return; }
    var box = $('[data-new-share-error]', dialog);
    $('[data-new-share-message]', dialog).textContent = message || '';
    box.hidden = !message;
  }

  function addOption(name, label) {
    $$('[data-volume-select]').forEach(function (select) {
      if ($$('option', select).some(function (o) { return o.value === name; })) { return; }
      var group = $$('optgroup', select).filter(function (g) { return g.label === 'Volumes of MatOS'; })[0];
      if (!group) {
        group = document.createElement('optgroup');
        group.label = 'Volumes of MatOS';
        select.insertBefore(group, select.options[1] || null);
      }
      var option = document.createElement('option');
      option.value = name;
      option.textContent = label;
      group.appendChild(option);
    });
  }

  if (dialog) {
    var form = $('[data-new-share-form]', dialog);
    form.addEventListener('submit', function (e) {
      if (!form.checkValidity()) { return; } // the toolkit shows what is missing
      e.preventDefault();
      var button = $('[data-new-share-submit]', form);
      button.disabled = true;
      button.classList.add('mat-loading');
      showError(null);
      var token = $('input[name="__RequestVerificationToken"]', form);
      fetch(form.getAttribute('action'), {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'RequestVerificationToken': token ? token.value : '' },
        body: new FormData(form)
      })
        .then(function (r) { return r.ok ? r.json() : { ok: false, message: 'MatOS answered ' + r.status + '.' }; })
        .then(function (answer) {
          if (!answer.ok) { showError(answer.message || 'The share was not made.'); return; }
          addOption(answer.name, answer.label);
          if (asking) { asking.value = answer.name; remember(asking); asking.dispatchEvent(new Event('change', { bubbles: true })); }
          dialog.close();
          if (window.MatUi && window.MatUi.toast) { window.MatUi.toast('The share ' + answer.name + ' works and is ready.', { tone: 'success' }); }
        })
        .catch(function () { showError('MatOS cannot be reached right now.'); })
        .then(function () { button.disabled = false; button.classList.remove('mat-loading'); });
    });
  }

  // ---- the further folders
  var rows = $('[data-mount-rows]');
  var add = $('[data-mount-add]');

  function renumber() {
    $$('[data-mount-row]', rows).forEach(function (row, i) {
      $$('[data-mount-field]', row).forEach(function (field) {
        var key = field.getAttribute('data-mount-field');
        field.name = 'Mounts[' + i + '].' + key;
        if (field.id) {
          var id = 'mount-' + i + '-' + (key === 'ReadOnly' ? 'ro' : key.toLowerCase());
          var label = $('label[for="' + field.id + '"]', row);
          field.id = id;
          if (label) { label.htmlFor = id; }
        }
      });
      var remove = $('[data-mount-remove]', row);
      if (remove) { remove.hidden = false; }
    });
  }

  if (rows && add) {
    add.hidden = false;
    renumber();
    add.addEventListener('click', function () {
      var last = $$('[data-mount-row]', rows).pop();
      var copy = last.cloneNode(true);
      $$('input[type=text], input:not([type])', copy).forEach(function (i) { i.value = ''; });
      $$('input[type=checkbox]', copy).forEach(function (i) { i.checked = false; });
      $$('select[data-volume-select]', copy).forEach(function (s) { s.value = ''; });
      rows.appendChild(copy);
      renumber();
      var focus = $('[data-mount-field="Volume"]', copy);
      if (focus) { focus.focus(); }
    });
    rows.addEventListener('click', function (e) {
      var remove = e.target.closest && e.target.closest('[data-mount-remove]');
      if (!remove) { return; }
      var row = remove.closest('[data-mount-row]');
      if ($$('[data-mount-row]', rows).length > 1) {
        row.remove();
      } else {
        $$('input[type=text], input:not([type])', row).forEach(function (i) { i.value = ''; });
        $$('input[type=checkbox]', row).forEach(function (i) { i.checked = false; });
        $$('select[data-volume-select]', row).forEach(function (s) { s.value = ''; });
      }
      renumber();
      add.focus();
    });
  }

  // ---- the install form: the volumes of the computer chosen (docs/ARCHITECTURE.md "Nodes")
  var where = $('[data-install-node]');
  var show = $('[data-install-where-show]');
  if (where && show) {
    show.hidden = true;
    if (show.parentElement) { show.parentElement.hidden = true; }
    where.addEventListener('change', function () { show.click(); });
  }
})();
