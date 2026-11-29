/* MatOS: the service worker of the push messages (docs/ARCHITECTURE.md "Notifications"). It does nothing else: no cache, no offline pages.
   A push message is JSON {title, body, url, tag, severity}, encrypted by MatOS for this browser (RFC 8291); a click opens MatOS at its url. */
self.addEventListener('push', function (event) {
  var data = {};
  try { data = event.data ? event.data.json() : {}; } catch (e) { data = { title: 'MatOS', body: event.data ? event.data.text() : '' }; }
  event.waitUntil(self.registration.showNotification(data.title || 'MatOS', {
    body: data.body || '',
    tag: data.tag || undefined,
    icon: '/img/logo.svg',
    badge: '/img/logo.svg',
    data: { url: data.url || '/' }
  }));
});

self.addEventListener('notificationclick', function (event) {
  event.notification.close();
  var target = new URL((event.notification.data && event.notification.data.url) || '/', self.location.origin);
  // A path of MatOS opens in the window of the home screen (#/path); an address of an app opens as it is.
  var url = target.origin === self.location.origin && target.pathname !== '/' ? self.location.origin + '/#' + target.pathname + target.search : target.href;
  event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then(function (list) {
    for (var i = 0; i < list.length; i++) {
      if (list[i].url.indexOf(self.location.origin) === 0 && 'focus' in list[i]) {
        var client = list[i];
        return client.navigate(url).then(function (c) { return c && c.focus(); }).catch(function () { return self.clients.openWindow(url); });
      }
    }
    return self.clients.openWindow(url);
  }));
});
