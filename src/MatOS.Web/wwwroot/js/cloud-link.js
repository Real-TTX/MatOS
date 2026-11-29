/* MatOS: the sign-in with the Mattiverse account (Pages/Shared/_CloudLink.cshtml, docs/SERVICES.md "Linking a MatOS").
   [data-cloud-link] holds the address of the endpoint. "Sign in with your Mattiverse account" posts it (with the antiforgery token of the page), shows the
   code and the button that opens the Mattiverse Cloud with the code, and asks every few seconds until the person confirmed it; then the page loads again.
   Text only, never HTML from an answer. */
(function () {
  'use strict';

  document.querySelectorAll('[data-cloud-link]').forEach(function (card) {
    if (card.getAttribute('data-cloud-link-ready')) { return; }
    card.setAttribute('data-cloud-link-ready', '1');

    var url = card.getAttribute('data-cloud-link');
    var start = card.querySelector('[data-cloud-link-start]');
    var startRow = card.querySelector('[data-cloud-link-start-row]');
    var wait = card.querySelector('[data-cloud-link-wait]');
    var code = card.querySelector('[data-cloud-link-code]');
    var open = card.querySelector('[data-cloud-link-open]');
    var status = card.querySelector('[data-cloud-link-status]');
    var error = card.querySelector('[data-cloud-link-error]');
    var timer = 0;
    if (!start) { return; }

    function token() {
      var input = document.querySelector('input[name="__RequestVerificationToken"]');
      return input ? input.value : '';
    }

    function fail(text) {
      clearTimeout(timer);
      wait.hidden = true;
      startRow.hidden = false;
      start.disabled = false;
      error.textContent = text;
      error.hidden = false;
    }

    function show(answer) {
      if (answer.state === 'linked') {
        status.textContent = 'Linked with ' + (answer.email || 'your account') + '.';
        window.location.reload();
        return;
      }
      if (answer.state === 'pending') {
        code.textContent = answer.userCode;
        if (answer.verificationUriComplete) { open.href = answer.verificationUriComplete; }
        wait.hidden = false;
        startRow.hidden = true;
        error.hidden = true;
        status.textContent = answer.message || 'Waiting for your confirmation …';
        timer = setTimeout(poll, 3000);
        return;
      }
      if (answer.state === 'none') { fail('The sign-in stopped. Please start it again.'); return; }
      fail(answer.message || 'The sign-in did not work. Please try again.');
    }

    function poll() {
      fetch(url, { credentials: 'same-origin', headers: { Accept: 'application/json' } })
        .then(function (r) { if (!r.ok) { throw new Error(String(r.status)); } return r.json(); })
        .then(show)
        .catch(function () { timer = setTimeout(poll, 5000); });
    }

    start.addEventListener('click', function () {
      start.disabled = true;
      error.hidden = true;
      fetch(url, { method: 'POST', credentials: 'same-origin', headers: { Accept: 'application/json', RequestVerificationToken: token() } })
        .then(function (r) { if (!r.ok) { throw new Error(String(r.status)); } return r.json(); })
        .then(show)
        .catch(function () { fail('The Mattiverse Cloud cannot be reached right now. Please try again in a moment.'); });
    });
  });
})();
