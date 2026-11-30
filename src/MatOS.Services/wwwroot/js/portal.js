/* MatOS Services: the behaviour of the portal of the Mattiverse Cloud (everything else is MatUi's matui.js, which also copies: data-copy).
   The live check of a name while it is typed (an input with data-name-check: GET /api/v1/names/{name}, the hint of its field says the answer), and the
   copy buttons, which show only where this runs. Text only, never HTML from an answer. The pages work without it. */
(function () {
  'use strict';

  var HINT = '3 to 32 characters: letters, digits and hyphens.';

  document.querySelectorAll('input[data-name-check]').forEach(function (input) {
    var status = document.getElementById(input.getAttribute('aria-describedby'));
    var base = input.getAttribute('data-name-check');
    var timer = 0;
    var asked = '';
    if (!status) { return; }

    function show(text, tone) {
      status.textContent = text;
      status.classList.toggle('mat-text-success', tone === 'yes');
      status.classList.toggle('mat-text-danger', tone === 'no');
    }

    function check() {
      var name = input.value.trim().toLowerCase();
      asked = name;
      if (!name) { show(HINT, ''); return; }
      fetch(base + encodeURIComponent(name), { headers: { Accept: 'application/json' } })
        .then(function (response) {
          if (asked !== name) { return null; }
          if (response.status === 429) { show('Not so fast. Wait a moment, then type again.', 'no'); return null; }
          return response.json();
        })
        .then(function (answer) {
          if (!answer || asked !== name) { return; }
          if (answer.available) { show(answer.address + ' is free.', 'yes'); }
          else if (answer.reason === 'taken') { show(answer.address + ' is taken. Try another name.', 'no'); }
          else if (answer.reason === 'reserved') { show(answer.name + ' is reserved. Try another name.', 'no'); }
          else if (answer.reason === 'blocked') { show(answer.address + ' is not available. Try another name.', 'no'); }
          else { show('3 to 32 characters: letters, digits and hyphens, not at the start or the end.', 'no'); }
        })
        .catch(function () { show(HINT, ''); });
    }

    input.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(check, 300); });
    if (input.value) { check(); }
  });

  document.querySelectorAll('[data-copy][hidden]').forEach(function (button) { button.hidden = false; });
})();
