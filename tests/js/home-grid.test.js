// The rules of the cells of the home screen (src/MatOS.Web/wwwroot/js/home-grid.js): node --test tests/js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const grid = require('../../src/MatOS.Web/wwwroot/js/home-grid.js');

const app = (key, cell) => ({ key, w: 1, h: 1, widget: false, cell: cell || null });
const widget = (key, w, h, cell) => ({ key, w, h, widget: true, cell: cell || null });
const cellsOf = at => Object.fromEntries(Object.entries(at).map(([k, p]) => [k, [p.c, p.r]]));

test('a page never arranged flows as before: one after the other, a widget after icons on the next row when its start is free, else on the next pair of columns', () => {
  // the start of the next row is Today's: the widget takes the next pair of columns on the row of the icons (as align() of before did)
  let at = cellsOf(grid.place([widget('w:today', 2, 2), app('a:1'), app('a:2'), app('a:3'), widget('w:apps', 2, 1), app('a:4')], 8, 6));
  assert.deepEqual(at, { 'w:today': [0, 0], 'a:1': [2, 0], 'a:2': [3, 0], 'a:3': [4, 0], 'w:apps': [6, 0], 'a:4': [2, 1] });
  // the start of the next row is free: the widget begins it
  at = cellsOf(grid.place([app('a:1'), app('a:2'), widget('w:apps', 2, 1), app('a:3')], 8, 6));
  assert.deepEqual(at, { 'a:1': [0, 0], 'a:2': [1, 0], 'w:apps': [0, 1], 'a:3': [2, 1] });
});

test('kept cells stay where they are, gaps included; a new thing takes the first free cell', () => {
  const at = cellsOf(grid.place([app('a:1', [5, 3]), app('a:2', [0, 0]), app('a:new')], 8, 6));
  assert.deepEqual(at, { 'a:2': [0, 0], 'a:1': [5, 3], 'a:new': [1, 0] });
});

test('a thing never reaches over the edge of a screen: a medium widget kept on the last row moves to the nearest free cell', () => {
  // a screen of 3 rows: a widget two rows high at row 2 would reach into the next screen
  const at = cellsOf(grid.place([app('a:1', [0, 0]), widget('w:x', 2, 2, [2, 2])], 4, 3));
  assert.notDeepEqual(at['w:x'], [2, 2]);
  assert.equal(Math.floor(at['w:x'][1] / 3), Math.floor((at['w:x'][1] + 1) / 3), 'on one screen');
});

test('two kept on the same cell: the first in reading order keeps it, the other the nearest free one', () => {
  const at = cellsOf(grid.place([app('a:1', [1, 1]), app('a:2', [1, 1])], 4, 6));
  assert.deepEqual(at['a:1'], [1, 1]);
  assert.equal(Math.abs(at['a:2'][0] - 1) + Math.abs(at['a:2'][1] - 1), 1, 'one step away');
});

test('a smaller grid (a phone): the kept cells of the phone are its own; a cell outside its columns moves to the nearest free one, nothing is lost', () => {
  const things = [app('a:1', [7, 0]), app('a:2', [0, 0]), widget('w:wide', 4, 2, [4, 1])];
  const wide = cellsOf(grid.place(things, 8, 6));
  assert.deepEqual(wide, { 'a:2': [0, 0], 'a:1': [7, 0], 'w:wide': [4, 1] });
  const narrow = grid.place(things, 4, 6);
  assert.equal(Object.keys(narrow).length, 3, 'everything placed');
  for (const p of Object.values(narrow)) { assert.ok(p.c + p.w <= 4, 'inside four columns'); }
  const taken = new Set();
  for (const p of Object.values(narrow)) {
    for (let y = p.r; y < p.r + p.h; y++) { for (let x = p.c; x < p.c + p.w; x++) { assert.ok(!taken.has(x + ',' + y), 'no overlap'); taken.add(x + ',' + y); } }
  }
});

test('drop onto an empty cell: it stays there, a gap before it, and every thing of the page is kept from now on', () => {
  const after = grid.drop([app('a:1'), app('a:2'), app('a:3')], 4, 6, 'a:3', 2, 3);
  assert.deepEqual(after, { 'a:1': [0, 0], 'a:2': [1, 0], 'a:3': [2, 3] });
});

test('drop onto a taken cell: the dragged one takes it, the one there moves aside to the nearest free cell', () => {
  const after = grid.drop([app('a:1', [0, 0]), app('a:2', [1, 0]), app('a:3', [3, 2])], 4, 6, 'a:3', 1, 0);
  assert.deepEqual(after['a:3'], [1, 0]);
  assert.deepEqual(after['a:1'], [0, 0], 'the others stay');
  assert.deepEqual(after['a:2'], [2, 0], 'the covered one: one step aside, the first in reading order');
});

test('what moves aside stays on its screen while it has room, even when the next screen is fewer steps away', () => {
  // screens of 2 rows, 4 columns: the only free cell of the first screen is (3, 1); the next screen begins at row 2
  const things = [app('a:1', [0, 0]), app('a:2', [1, 0]), app('a:3', [2, 0]), app('a:4', [3, 0]), app('a:5', [0, 1]), app('a:6', [1, 1]), app('a:7', [2, 1]), app('a:new', [0, 2])];
  const after = grid.drop(things, 4, 2, 'a:new', 0, 0);
  assert.deepEqual(after['a:new'], [0, 0]);
  assert.deepEqual(after['a:1'], [3, 1], 'on the same screen, though (0, 2) on the next is one step away');
});

test('a widget dropped over icons pushes each aside; nothing overlaps afterwards', () => {
  const things = [app('a:1', [0, 0]), app('a:2', [1, 0]), app('a:3', [0, 1]), widget('w:m', 2, 2, [2, 2])];
  const after = grid.drop(things, 4, 6, 'w:m', 0, 0);
  assert.deepEqual(after['w:m'], [0, 0]);
  const at = grid.place(things.map(t => ({ ...t, cell: after[t.key] })), 4, 6);
  assert.deepEqual(cellsOf(at), after, 'the cells answered are the ones placed');
});

test('a drop past the edge of the grid comes back inside it, and below the edge of a screen it would reach over', () => {
  const after = grid.drop([widget('w:m', 2, 2), app('a:1')], 4, 3, 'w:m', 3, 2);
  assert.deepEqual(after['w:m'], [2, 3], 'inside four columns, on the next screen');
});

test('the home screen as it comes: later things fill what is left of a screen before the next one begins', () => {
  // a screen of 2 rows and 4 columns: the medium widget does not fit after the icons of row 1, the icon after it does
  const things = [app('a:1'), app('a:2'), app('a:3'), app('a:4'), app('a:5'), widget('w:m', 2, 2), app('a:6')];
  const plain = cellsOf(grid.place(things, 4, 2));
  assert.deepEqual(plain['a:6'], [2, 2], 'without: on the next screen after the widget');
  const filled = cellsOf(grid.place(things, 4, 2, { fillUp: true }));
  assert.deepEqual(filled['w:m'], [0, 2]);
  assert.deepEqual(filled['a:6'], [1, 1], 'with: in what was left of the first screen');
});

test('the screen of a row', () => {
  assert.equal(grid.screenOf(0, 5), 0);
  assert.equal(grid.screenOf(4, 5), 0);
  assert.equal(grid.screenOf(5, 5), 1);
  assert.equal(grid.screenOf(12, Infinity), 0);
});
