/* MatOS: the backups (Pages/Backups, css/backups.css; docs/ARCHITECTURE.md "Backup tasks"). Plain JavaScript, no build step, no inline style in the markup.
   - The chart of a task's runs: each bar says its height in data-value (percent); this gives it as --mv-bk-h.
   - The wizard of a task: the summary of its last step ([data-bk-sum="what|where|when|keep"]) follows the fields of the steps before, with the words the
     choices carry (data-bk-label) and the same phrases as the server (BackupPlan.cs: PlanWhen.Describe, PlanKeep.Describe); a link of the summary of
     errors shows the step of its field. */
(function () {
  'use strict';

  function $(sel, scope) { return (scope || document).querySelector(sel); }
  function $$(sel, scope) { return Array.prototype.slice.call((scope || document).querySelectorAll(sel)); }

  // ------------------------------------------------------------------ the chart

  function sizeBars(scope) {
    $$('.mv-bk-chart__bar[data-value]', scope).forEach(function (bar) {
      var value = Math.max(0, Math.min(100, parseFloat(bar.getAttribute('data-value')) || 0));
      bar.style.setProperty('--mv-bk-h', value + '%');
    });
  }

  sizeBars(document);
  // A running task fetches parts of its page again (js/matos.js data-live): the bars that come new get their heights too.
  if ($('[data-live]') && window.MutationObserver) {
    new MutationObserver(function () { sizeBars(document); }).observe(document.body, { childList: true, subtree: true });
  }

  // ------------------------------------------------------------------ the version browser
  // An app or a volume chosen (?of=, also back from a delete): where the browser is one column (a phone, a narrow window) its versions are under the list, so
  // the page opens at them; side by side the page stays at the top.

  var browser = $('[data-bk-browser]');
  var versions = document.getElementById('versions-title');
  if (browser && versions && /[?&]of=/.test(location.search) && getComputedStyle(browser).gridTemplateColumns.trim().split(/\s+/).length === 1) {
    versions.scrollIntoView({ block: 'start' });
  }

  // ------------------------------------------------------------------ the summary of the wizard

  var form = $('form[data-plan-form]');
  if (!form) { return; }

  function checked(name) { return $('input[name="' + name + '"]:checked', form); }
  function value(id) { var el = form.querySelector('#' + id); return el ? el.value : ''; }
  function number(id) { return parseInt(value(id), 10) || 0; }
  function plural(n, word) { return n + ' ' + word + (n === 1 ? '' : 's'); }
  function ordinal(n) {
    var tens = n % 100;
    if (tens >= 11 && tens <= 13) { return n + 'th'; }
    return n + (['th', 'st', 'nd', 'rd'][n % 10] || 'th');
  }
  function set(key, text) { var dd = $('[data-bk-sum="' + key + '"]', form); if (dd) { dd.textContent = text; } }

  function what() {
    var mode = checked('Input.What');
    if (!mode || mode.value !== 'chosen') { return 'All apps, also the ones installed later'; }
    var names = $$('input[name="Input.Apps"]:checked, input[name="Input.Volumes"]:checked', form).map(function (box) { return box.getAttribute('data-bk-label') || box.value; });
    return names.length ? names.join(', ') : 'Nothing chosen yet';
  }

  function where() {
    var target = checked('Input.Target');
    return target ? target.getAttribute('data-bk-label') || 'This machine' : 'This machine';
  }

  function when() {
    var repeat = checked('Input.Repeat');
    var at = value('Input_Time') || '03:00';
    switch (repeat ? repeat.value : 'Daily') {
      case 'Weekly': return 'Every week on ' + value('Input_Weekday') + ' at ' + at;
      case 'Monthly': return 'Every month on the ' + ordinal(number('Input_DayOfMonth') || 1) + ' at ' + at;
      case 'Manual': return 'By hand only';
      case 'Cron': return 'Cron ' + (value('Input_Cron').trim() || '…');
      default: return 'Every day at ' + at;
    }
  }

  function keep() {
    var mode = checked('Input.KeepMode');
    if (!mode || mode.value === 'smart') { return 'Smart recycle: daily for 7 days, weekly for 4 weeks, monthly for 6 months'; }
    if (mode.value === 'last') {
      var last = number('Input_KeepLast');
      return last === 1 ? 'The last one' : 'The last ' + last;
    }

    var parts = [];
    if (number('Input_KeepDaily') > 0) { parts.push('daily for ' + plural(number('Input_KeepDaily'), 'day')); }
    if (number('Input_KeepWeekly') > 0) { parts.push('weekly for ' + plural(number('Input_KeepWeekly'), 'week')); }
    if (number('Input_KeepMonthly') > 0) { parts.push('monthly for ' + plural(number('Input_KeepMonthly'), 'month')); }
    if (!parts.length) { return 'Nothing: keep at least one'; }
    var text = parts.join(', ');
    return text.charAt(0).toUpperCase() + text.slice(1);
  }

  function update() {
    set('what', what());
    set('where', where());
    set('when', when());
    set('keep', keep());
  }

  // A link of the summary of errors names a field that may be in a step that is hidden: that step is shown first (in the capture phase, before the
  // toolkit moves the focus to the field).
  document.addEventListener('click', function (e) {
    var link = e.target.closest ? e.target.closest('[data-validation-summary] a[href^="#"]') : null;
    var field = link && document.getElementById(link.getAttribute('href').slice(1));
    var step = field && field.closest('.mat-wizard__step');
    if (!step || !window.MatUi || !window.MatUi.wizard) { return; }
    var steps = $$('.mat-wizard__step', form);
    window.MatUi.wizard.go(form, steps.indexOf(step) + 1);
  }, true);

  form.addEventListener('change', update);
  form.addEventListener('input', update);
  update();
})();
