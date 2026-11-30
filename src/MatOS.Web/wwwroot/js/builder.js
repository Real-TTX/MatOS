/* The App Builder (Pages/Builder): the page of an app reads itself again when the version it shows being written or built is done, so the new version, its
   summary and its buttons appear. The log itself is matos.js's job viewer ([data-job-log]), which sends "job-finished". */
(function () {
  'use strict';

  var live = document.querySelector('[data-builder-live]');
  if (!live) { return; }

  live.addEventListener('job-finished', function () {
    setTimeout(function () { location.reload(); }, 1200);
  });
})();
