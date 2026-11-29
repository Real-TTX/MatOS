/* MatOS: push messages in this browser (Pages/Account/Notifications.cshtml, docs/ARCHITECTURE.md "Notifications"). Plain JavaScript, no build step.
   The service worker /sw.js shows a message the push service brings; this page subscribes the browser with MatOS's VAPID key (GET /api/push/key) and tells
   MatOS where to send (POST /api/push/subscribe), or takes it back. Only on https: the page shows the buttons only there. */
(function () {
  'use strict';

  var box = document.querySelector('[data-push]');
  if (!box) { return; }
  var on = box.querySelector('[data-push-on]');
  var off = box.querySelector('[data-push-off]');
  var state = box.querySelector('[data-push-state]');
  var tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');
  var token = tokenInput ? tokenInput.value : '';

  function say(text) { if (state) { state.textContent = text; } }
  function show(subscribed) {
    on.hidden = subscribed;
    off.hidden = !subscribed;
  }
  function keyBytes(base64url) {
    var s = base64url.replace(/-/g, '+').replace(/_/g, '/');
    while (s.length % 4) { s += '='; }
    var raw = atob(s);
    var out = new Uint8Array(raw.length);
    for (var i = 0; i < raw.length; i++) { out[i] = raw.charCodeAt(i); }
    return out;
  }
  function post(url, body) {
    return fetch(url, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
      body: JSON.stringify(body)
    }).then(function (r) { return r.json().catch(function () { return {}; }).then(function (j) { j.status = r.status; return j; }); });
  }

  if (!('serviceWorker' in navigator) || !('PushManager' in window) || !window.isSecureContext) {
    say('This browser cannot receive push messages.');
    return;
  }

  var registration = navigator.serviceWorker.register('/sw.js', { scope: '/' });
  registration.then(function (reg) { return reg.pushManager.getSubscription(); })
    .then(function (sub) {
      show(!!sub);
      say(sub ? 'This browser gets push messages.' : (Notification.permission === 'denied' ? 'This browser blocks notifications of MatOS: allow them in its site settings.' : ''));
    })
    .catch(function () { say('The service worker of MatOS could not start in this browser.'); });

  on.addEventListener('click', function () {
    on.disabled = true;
    say('Asking the browser…');
    Promise.all([registration, fetch('/api/push/key', { credentials: 'same-origin' }).then(function (r) { return r.json(); })])
      .then(function (both) {
        var reg = both[0];
        return Notification.requestPermission().then(function (permission) {
          if (permission !== 'granted') { throw new Error('denied'); }
          return reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(both[1].key) });
        });
      })
      .then(function (sub) { return post('/api/push/subscribe', sub.toJSON()); })
      .then(function (answer) {
        if (answer.ok) { show(true); say('This browser gets push messages. Reload the page to see it in the list.'); } else { say(answer.error || 'MatOS did not take the subscription.'); }
      })
      .catch(function (e) {
        say(e && e.message === 'denied' ? 'The browser did not allow notifications. Allow them in its site settings and try again.' : 'Push could not be turned on in this browser.');
      })
      .then(function () { on.disabled = false; });
  });

  off.addEventListener('click', function () {
    off.disabled = true;
    registration.then(function (reg) { return reg.pushManager.getSubscription(); })
      .then(function (sub) {
        if (!sub) { return null; }
        var endpoint = sub.endpoint;
        return sub.unsubscribe().then(function () { return post('/api/push/unsubscribe', { endpoint: endpoint }); });
      })
      .then(function () { show(false); say('This browser gets no push messages any more.'); })
      .catch(function () { say('Push could not be turned off.'); })
      .then(function () { off.disabled = false; });
  });
})();
