#!/usr/bin/env node
// Draws the pixel icons of the look Retro (src/MatOS.Web/wwwroot/img/retro/*.png, used by css/os-retro.css): 32 x 32 pixels each, own drawings from simple shapes,
// shown without smoothing. No tool and no package is needed:
//   node scripts/retro-icons/draw.js
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');

const out = path.join(__dirname, '..', '..', 'src', 'MatOS.Web', 'wwwroot', 'img', 'retro');
const K = '#000000', W = '#ffffff', G = '#c0c0c0', D = '#808080', L = '#dfdfdf', Y = '#ffd850', O = '#c08a10', B = '#1084d0', N = '#000080', R = '#d02020', E = '#108040', V = '#8558ec', P = '#5a34b8';
const N32 = 32;

function canvas() {
  const px = Array.from({ length: N32 * N32 }, () => null);
  const c = {
    px,
    dot(x, y, col) { if (x >= 0 && y >= 0 && x < N32 && y < N32) { px[Math.round(y) * N32 + Math.round(x)] = col; } return c; },
    fill(x, y, w, h, col) { for (let j = y; j < y + h; j++) { for (let i = x; i < x + w; i++) { c.dot(i, j, col); } } return c; },
    // a box with a black line around it, light at the top left and dark at the bottom right
    box(x, y, w, h, col, hi, lo) {
      c.fill(x, y, w, h, K).fill(x + 1, y + 1, w - 2, h - 2, col);
      if (hi) { c.fill(x + 1, y + 1, w - 2, 1, hi).fill(x + 1, y + 1, 1, h - 2, hi); }
      if (lo) { c.fill(x + 1, y + h - 2, w - 2, 1, lo).fill(x + w - 2, y + 1, 1, h - 2, lo); }
      return c;
    },
    line(x0, y0, x1, y1, col) {
      const n = Math.max(Math.abs(x1 - x0), Math.abs(y1 - y0)) || 1;
      for (let i = 0; i <= n; i++) { c.dot(Math.round(x0 + (x1 - x0) * i / n), Math.round(y0 + (y1 - y0) * i / n), col); }
      return c;
    },
    disc(cx, cy, r, col, edge) {
      for (let y = 0; y < N32; y++) {
        for (let x = 0; x < N32; x++) {
          const d = Math.hypot(x - cx, y - cy);
          if (d <= r) { c.dot(x, y, edge && d > r - 1.05 ? edge : typeof col === 'function' ? col(x - cx, y - cy) : col); }
        }
      }
      return c;
    },
  };
  return c;
}

const icons = {
  // a shopping bag with four coloured squares
  store(c) {
    c.box(5, 10, 22, 20, W, null, G).fill(11, 5, 10, 1, K).fill(10, 6, 1, 7, K).fill(21, 6, 1, 7, K);
    c.fill(10, 15, 5, 5, R).fill(17, 15, 5, 5, E).fill(10, 22, 5, 5, B).fill(17, 22, 5, 5, Y);
  },
  // four programs
  apps(c) {
    [[3, 3, B], [17, 3, Y], [3, 17, E], [17, 17, R]].forEach(([x, y, col]) => c.box(x, y, 12, 12, G, W, D).fill(x + 2, y + 2, 8, 2, N).box(x + 3, y + 5, 6, 5, col));
  },
  // a safe
  backups(c) {
    c.box(3, 3, 26, 24, G, W, D).fill(5, 27, 4, 3, K).fill(23, 27, 4, 3, K).box(6, 6, 20, 18, L, W, D);
    c.disc(16, 15, 6, W, K).disc(16, 15, 2, D).line(16, 9, 16, 12, K).line(16, 18, 16, 21, K).line(10, 15, 13, 15, K).line(19, 15, 22, 15, K).fill(24, 10, 1, 3, D).fill(24, 18, 1, 3, D);
  },
  // a gear on a panel
  settings(c) {
    for (let a = 0; a < 8; a++) { const x = Math.round(15.5 + 11 * Math.cos(a * Math.PI / 4)), y = Math.round(15.5 + 11 * Math.sin(a * Math.PI / 4)); c.box(x - 3, y - 3, 7, 7, G); }
    c.disc(15.5, 15.5, 10.5, (x, y) => (x + y < -6 ? W : x + y > 7 ? D : G), K).disc(15.5, 15.5, 10, (x, y) => (x + y < -7 ? W : x + y > 8 ? D : G)).disc(15.5, 15.5, 4.6, N, K).disc(15.5, 15.5, 2, B);
  },
  // a screen with a curve
  activity(c) {
    c.box(2, 4, 28, 20, G, W, D).box(5, 7, 22, 14, '#002800');
    for (let i = 7; i < 26; i += 4) { c.fill(i, 8, 1, 12, '#005000'); }
    c.line(6, 16, 10, 16, '#40ff70').line(10, 16, 12, 10, '#40ff70').line(12, 10, 15, 19, '#40ff70').line(15, 19, 18, 12, '#40ff70').line(18, 12, 20, 16, '#40ff70').line(20, 16, 25, 16, '#40ff70');
    c.fill(12, 24, 8, 3, D).box(8, 26, 16, 4, G, W, D);
  },
  // a window with bars
  tasks(c) {
    c.box(3, 3, 26, 26, G, W, D).fill(5, 5, 22, 4, N).fill(23, 6, 3, 2, G).box(6, 11, 20, 15, W);
    [[8, 9, E], [12, 5, E], [16, 11, Y], [20, 7, R]].forEach(([x, h, col]) => c.fill(x, 25 - h, 3, h, col));
  },
  // an open folder with a sheet
  files(c) {
    c.box(4, 6, 11, 5, Y).box(4, 9, 23, 18, O).box(9, 4, 15, 18, W).fill(12, 8, 9, 1, B).fill(12, 11, 9, 1, B);
    for (let i = 0; i < 14; i++) { const x = 3 + Math.floor(i / 5); c.fill(x - (i > 12 ? 0 : 0), 28 - i, 25, 1, Y); c.dot(x - 1, 28 - i, K).dot(x + 25, 28 - i, K); }
    c.fill(5, 14, 25, 1, K).fill(2, 29, 26, 1, K).fill(6, 15, 23, 1, W);
  },
  // two people
  users(c) {
    const one = (x, y, shirt) => c.disc(x, y, 5, '#ffcf9e', K).fill(x - 4, y - 5, 9, 3, '#5a3210').box(x - 7, y + 6, 15, 11, shirt, W).fill(x - 1, y + 7, 3, 4, W);
    one(20, 8, E); one(11, 13, B);
  },
  // one person on a card
  account(c) {
    c.box(2, 5, 28, 22, W, null, G).fill(3, 6, 26, 4, N).disc(10, 16, 3.6, '#ffcf9e', K).fill(8, 13, 5, 2, '#5a3210').box(5, 20, 11, 6, V, null, null);
    c.fill(19, 13, 8, 1, K).fill(19, 16, 8, 1, D).fill(19, 19, 6, 1, D).fill(19, 22, 7, 1, D);
  },
  // bricks and a trowel
  builder(c) {
    [[2, 24, 9], [11, 24, 9], [20, 24, 10], [2, 18, 5], [7, 18, 9], [16, 18, 9], [2, 12, 9], [11, 12, 9]].forEach(([x, y, w]) => c.box(x, y, w, 6, '#c8502c', '#f08a60'));
    for (let i = 0; i < 8; i++) { c.fill(20 + Math.floor(i / 2), 2 + i, 9 - i, 1, i === 0 ? K : L).dot(20 + Math.floor(i / 2), 2 + i, K).dot(28 - Math.floor(i / 2), 2 + i, K); }
    c.fill(24, 9, 2, 4, D).box(23, 12, 4, 6, '#a0642c');
  },
  // the planet of MatOS with its orbit
  matos(c) {
    const ring = (from) => { for (let a = 0; a < 360; a += 1) { const t = a * Math.PI / 180, u = 15 * Math.cos(t), v = 4.6 * Math.sin(t); if ((Math.sin(t) > 0) === from) { const x = 15.5 + u * .92 + v * .39, y = 15.5 - u * .39 + v * .92; c.dot(Math.round(x), Math.round(y), Y).dot(Math.round(x), Math.round(y) + 1, O); } } };
    ring(false);
    c.disc(15.5, 15.5, 9.4, (x, y) => (x + y < -7 ? '#d8c8ff' : x + y < 3 ? V : P), K);
    ring(true);
    c.fill(27, 3, 2, 2, W);
  },
  // a window with nothing special in it
  window(c) { c.box(3, 5, 26, 22, G, W, D).fill(5, 7, 22, 4, N).fill(23, 8, 3, 2, G).box(5, 12, 22, 13, W); },
  // a closed folder
  folder(c) { c.box(3, 6, 12, 6, Y).box(3, 9, 26, 18, Y, W, O).fill(4, 9, 10, 1, Y); },
  // an hour glass
  wait(c) {
    c.box(7, 2, 18, 4, G, W, D).box(7, 26, 18, 4, G, W, D);
    for (let i = 0; i < 10; i++) {
      const h = Math.min(7, 8 - Math.floor(i * .75));
      c.fill(16 - h, 6 + i, h * 2, 1, i < 4 ? W : Y).dot(15 - h, 6 + i, K).dot(16 + h, 6 + i, K);
      c.fill(16 - h, 25 - i, h * 2, 1, i < 4 ? Y : W).dot(15 - h, 25 - i, K).dot(16 + h, 25 - i, K);
    }
    c.fill(15, 14, 2, 8, Y);
  },
};

function crc(buf) {
  let r = ~0;
  for (const b of buf) { r ^= b; for (let i = 0; i < 8; i++) { r = (r >>> 1) ^ (r & 1 ? 0xedb88320 : 0); } }
  return ~r >>> 0;
}
function chunk(type, data) {
  const body = Buffer.concat([Buffer.from(type, 'latin1'), data]);
  const len = Buffer.alloc(4), sum = Buffer.alloc(4);
  len.writeUInt32BE(data.length); sum.writeUInt32BE(crc(body));
  return Buffer.concat([len, body, sum]);
}
function png(px) {
  const head = Buffer.alloc(13);
  head.writeUInt32BE(N32, 0); head.writeUInt32BE(N32, 4); head[8] = 8; head[9] = 6;
  const raw = Buffer.alloc(N32 * (N32 * 4 + 1));
  px.forEach((col, i) => {
    if (!col) { return; }
    const at = Math.floor(i / N32) * (N32 * 4 + 1) + 1 + (i % N32) * 4;
    raw.writeUIntBE(parseInt(col.slice(1), 16), at, 3); raw[at + 3] = 255;
  });
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', head), chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
}

fs.mkdirSync(out, { recursive: true });
for (const [name, draw] of Object.entries(icons)) {
  const c = canvas();
  draw(c);
  fs.writeFileSync(path.join(out, name + '.png'), png(c.px));
}
console.log(Object.keys(icons).length + ' icons in ' + path.relative(process.cwd(), out));
