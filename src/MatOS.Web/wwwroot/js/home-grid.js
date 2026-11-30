/* MatOS: the cells of the home screen (free positioning). Pure rules, no page: js/os.js uses them in the browser (window.MatOSGrid), tests/js/home-grid.test.js
   with node. Plain JavaScript, no build step.

   A page of the home screen is a grid of cells: as many columns as the screen has (8, 6 or 4: css/os.css), and as many rows as the person likes; the screen
   shows `rows` of them at a time, and what lies below continues on the next screen (a "screen" of the page, data-continues in js/os.js). An app or a folder
   takes one cell, a widget two by one (small), two by two (medium) or four by two (wide). A thing never reaches over the edge of a screen.

   A thing the person put somewhere has its cell (c, r: column and row from 0, the row counted from the top of the person's page, over all its screens) for
   this number of columns; the cells of another number of columns are kept apart (a phone and a large screen each keep their own arrangement). Gaps stay.

   - place(): every thing of a page gets its cell. The kept cells first (in reading order of those cells), each where it was if it is inside the grid, does
     not reach over the edge of a screen and is free; then the others, in their order: on a page the person never arranged here, as it flows (one after the
     other from the top left, an earlier one never moves for a later one, a widget that follows icons begins on the next row when that place is free, a widget
     on an even column); else each at the first free cell from the top left (a new app, one added from All apps, one whose cell no longer fits).
   - drop(): a thing let go at a cell takes it (moved inside the grid and below the edge of a screen it would reach over); what it covers moves aside to the
     nearest free cell (the fewest steps, then the first in reading order). The answer is the cells of every thing of the page: once the person put one
     thing somewhere, the whole page is theirs and nothing moves by itself any more.
*/
(function (root, factory) {
  if (typeof module === 'object' && module.exports) { module.exports = factory(); } else { root.MatOSGrid = factory(); }
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  // How far down a page may reach (rows), so a search for a free cell always ends.
  var MAX_ROWS = 400;

  function free(taken, c, r, w, h, cols) {
    if (c < 0 || r < 0 || c + w > cols || r + h > MAX_ROWS) { return false; }
    for (var y = r; y < r + h; y++) {
      for (var x = c; x < c + w; x++) { if (taken[y * cols + x]) { return false; } }
    }
    return true;
  }
  function take(taken, c, r, w, h, cols, key) {
    for (var y = r; y < r + h; y++) {
      for (var x = c; x < c + w; x++) { taken[y * cols + x] = key; }
    }
  }
  // A thing of h rows starting at row r stays on one screen of `rows` rows (a thing taller than a screen starts at the top of one).
  function onOneScreen(r, h, rows) {
    if (!rows || rows === Infinity) { return true; }
    if (h >= rows) { return r % rows === 0; }
    return Math.floor(r / rows) === Math.floor((r + h - 1) / rows);
  }
  function fits(taken, c, r, w, h, cols, rows) { return onOneScreen(r, h, rows) && free(taken, c, r, w, h, cols); }
  function widthOf(t, cols) { return Math.max(1, Math.min(t.w || 1, cols)); }
  function heightOf(t) { return Math.max(1, t.h || 1); }

  // The first cell in reading order from (c0, r0) where the thing fits; widgets only on an even column (they line up in pairs, as on a phone).
  function firstFit(taken, t, cols, rows, c0, r0) {
    var w = widthOf(t, cols);
    var h = heightOf(t);
    for (var r = r0; r < MAX_ROWS; r++) {
      for (var c = r === r0 ? c0 : 0; c + w <= cols; c++) {
        if (w > 1 && c % 2 === 1) { continue; }
        if (fits(taken, c, r, w, h, cols, rows)) { return { c: c, r: r }; }
      }
    }
    return null;
  }

  // The free cell nearest to (c0, r0): on the same screen while it has room (a thing that moves aside stays in sight), the fewest steps across and down, then
  // the first in reading order.
  function nearest(taken, t, cols, rows, c0, r0) {
    var w = widthOf(t, cols);
    var h = heightOf(t);
    var best = null;
    var bestD = Infinity;
    var finite = rows && rows !== Infinity;
    var home = finite ? Math.floor(r0 / rows) : 0;
    var away = 10000;
    var maxR = Math.min(MAX_ROWS - h, r0 + (finite ? rows * 2 : 40) + h);
    for (var r = 0; r <= maxR; r++) {
      if (Math.abs(r - r0) > bestD) { if (r > r0) { break; } continue; }
      for (var c = 0; c + w <= cols; c++) {
        var d = Math.abs(c - c0) + Math.abs(r - r0) + (finite && Math.floor(r / rows) !== home ? away : 0);
        if (d >= bestD) { continue; }
        if (fits(taken, c, r, w, h, cols, rows)) { best = { c: c, r: r }; bestD = d; }
      }
    }
    return best || firstFit(taken, t, cols, rows, 0, 0);
  }

  function valid(cell, cols) {
    return Array.isArray(cell) && cell.length === 2 && Number.isInteger(cell[0]) && Number.isInteger(cell[1]) && cell[0] >= 0 && cell[1] >= 0 && cell[0] < cols && cell[1] < MAX_ROWS;
  }

  // things: [{ key, w, h, widget, cell: [c, r] | null }] in their order on the page. Answer: { key: { c, r, w, h } }.
  // opts.fillUp (the home screen as it comes): when a thing has to begin the next screen, the later ones that fit in what is left of the screen before take it
  // first, so that screen has no empty band at its end.
  function place(things, cols, rows, opts) {
    var fillUp = !!(opts && opts.fillUp) && rows && rows !== Infinity;
    var taken = [];
    var at = {};
    var kept = things.filter(function (t) { return valid(t.cell, cols); });
    var arranged = kept.length > 0;
    kept.slice().sort(function (a, b) { return a.cell[1] - b.cell[1] || a.cell[0] - b.cell[0]; }).forEach(function (t) {
      var w = widthOf(t, cols);
      var h = heightOf(t);
      var c = Math.min(t.cell[0], cols - w);
      if (fits(taken, c, t.cell[1], w, h, cols, rows)) {
        take(taken, c, t.cell[1], w, h, cols, t.key);
        at[t.key] = { c: c, r: t.cell[1], w: w, h: h };
      }
    });
    var cursor = { c: 0, r: 0 };
    var back = null;
    var prev = null;
    things.forEach(function (t) {
      if (at[t.key]) { prev = t; return; }
      var w = widthOf(t, cols);
      var h = heightOf(t);
      var spot = null;
      if (!arranged && back) {
        // what is left of the screen a thing could not finish
        var there = firstFit(taken, t, cols, rows, back.c, back.r);
        if (there && screenOf(there.r, rows) === screenOf(back.r, rows)) {
          take(taken, there.c, there.r, w, h, cols, t.key);
          at[t.key] = { c: there.c, r: there.r, w: w, h: h };
          back = there.c + w >= cols ? { c: 0, r: there.r + 1 } : { c: there.c + w, r: there.r };
          prev = t;
          return;
        }
      }
      if (arranged) {
        // a kept cell that no longer fits (another size of the screen, a widget grown): the nearest free one; a new thing: the first free one
        spot = Array.isArray(t.cell) && t.cell.length === 2
          ? nearest(taken, t, cols, rows, Math.max(0, Math.min(t.cell[0] | 0, cols - w)), Math.max(0, t.cell[1] | 0))
          : firstFit(taken, t, cols, rows, 0, 0);
      } else {
        // as it flows: on from the one before; a widget after icons on the next row, when its start is free
        var from = cursor;
        if (t.widget && prev && !prev.widget && at[prev.key] && free(taken, 0, at[prev.key].r + 1, 1, 1, cols)) { from = { c: 0, r: at[prev.key].r + 1 }; }
        spot = firstFit(taken, t, cols, rows, from.c, from.r);
      }
      if (!spot) { return; }
      if (fillUp && !arranged && !back && screenOf(spot.r, rows) > screenOf(cursor.r, rows)) { back = cursor; }
      take(taken, spot.c, spot.r, w, h, cols, t.key);
      at[t.key] = { c: spot.c, r: spot.r, w: w, h: h };
      cursor = { c: spot.c + w, r: spot.r };
      if (cursor.c >= cols) { cursor = { c: 0, r: spot.r + 1 }; }
      prev = t;
    });
    return at;
  }

  // The thing `key` let go at the cell (c, r): the cells of every thing of the page afterwards, { key: [c, r] }.
  function drop(things, cols, rows, key, c, r) {
    var now = place(things, cols, rows);
    var moving = things.filter(function (t) { return t.key === key; })[0];
    if (!moving) { return cells(now); }
    var w = widthOf(moving, cols);
    var h = heightOf(moving);
    c = Math.max(0, Math.min(c, cols - w));
    r = Math.max(0, Math.min(r, MAX_ROWS - h));
    // below the edge of a screen it would reach over (the top of the next screen)
    if (!onOneScreen(r, h, rows)) { r = (Math.floor(r / rows) + 1) * rows; }
    var taken = [];
    var after = {};
    take(taken, c, r, w, h, cols, key);
    after[key] = { c: c, r: r, w: w, h: h };
    var covered = [];
    things.forEach(function (t) {
      if (t.key === key || !now[t.key]) { return; }
      var p = now[t.key];
      if (free(taken, p.c, p.r, p.w, p.h, cols)) { return; }
      covered.push(t);
    });
    // the others stay where they are
    things.forEach(function (t) {
      if (t.key === key || !now[t.key] || covered.indexOf(t) >= 0) { return; }
      var p = now[t.key];
      take(taken, p.c, p.r, p.w, p.h, cols, t.key);
      after[t.key] = p;
    });
    // what it covers moves aside, the first in reading order first
    covered.sort(function (a, b) { return now[a.key].r - now[b.key].r || now[a.key].c - now[b.key].c; }).forEach(function (t) {
      var p = now[t.key];
      var spot = nearest(taken, t, cols, rows, p.c, p.r);
      if (!spot) { return; }
      take(taken, spot.c, spot.r, p.w, p.h, cols, t.key);
      after[t.key] = { c: spot.c, r: spot.r, w: p.w, h: p.h };
    });
    return cells(after);
  }

  function cells(at) {
    var out = {};
    Object.keys(at).forEach(function (k) { out[k] = [at[k].c, at[k].r]; });
    return out;
  }

  // The screen a cell is on (0 the first), and its row there.
  function screenOf(r, rows) { return !rows || rows === Infinity ? 0 : Math.floor(r / rows); }

  return { place: place, drop: drop, cells: cells, screenOf: screenOf, MAX_ROWS: MAX_ROWS };
});
