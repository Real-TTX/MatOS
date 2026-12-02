// Still more wallpapers for MatOS, all drawn (nothing downloaded), with the kit of scenes.js: layered silhouettes, haze, SVG noise, and glow for neon.
// City and cyberpunk: neon (a city of towers in the rain), synthwave (a sun over a grid), alley (a night alley of signs);
// cars (shapes of our own, no make): roadster (a sports car on the coast road at dusk), trails (a highway at night, long exposure), retro (a wedge coupe under neon);
// abstract: glass (frosted panes over colour), mesh (a mesh gradient), chrome (liquid metal), lowpoly (mountains in facets), blocks (an isometric town);
// nature and space: planet (a ringed planet rising over a moon), ocean (the deep sea), blossom (cherry blossoms), lake (peaks mirrored in a lake).
// The signs carry made-up glyphs, never words: no real brand, place or script.
// node more.js <out folder> [names...] (render.js calls it)
const fs = require('fs');
const path = require('path');
const { W, H, rng, f, full, svg, line, ridge, stars, treeline, mist, band, fade, grainDef, grain } = require('./scenes.js').kit;
const OUT = process.argv[2];

// Neon: a blur under the shape, twice, so the tube glows.
const glowDef = (id, sd) => `<filter id="${id}" x="-50%" y="-50%" width="200%" height="200%" color-interpolation-filters="sRGB"><feGaussianBlur in="SourceGraphic" stdDeviation="${sd}" result="b"/>
    <feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>`;
const glowFull = (id, sd) => `<filter id="${id}" ${full} color-interpolation-filters="sRGB"><feGaussianBlur in="SourceGraphic" stdDeviation="${sd}" result="b"/>
    <feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>`;
// Glyphs of no script: each cell a few strokes, so a sign reads as writing without saying anything.
function glyphs(r, x, y, w, h, color, vertical, sw = 2) {
  const cell = vertical ? w * 0.8 : h * 0.8;
  const n = Math.max(1, Math.floor((vertical ? h : w) / (cell * 1.15)));
  let d = '';
  for (let i = 0; i < n; i++) {
    const cx = vertical ? x + (w - cell) / 2 : x + (w - n * cell * 1.15) / 2 + i * cell * 1.15 + cell * 0.075;
    const cy = vertical ? y + (h - n * cell * 1.15) / 2 + i * cell * 1.15 + cell * 0.075 : y + (h - cell) / 2;
    const k = 2 + Math.floor(r() * 3);
    for (let s = 0; s < k; s++) {
      const a = Math.floor(r() * 4), b = Math.floor(r() * 4), c = Math.floor(r() * 4);
      const P = (u, v) => `${f(cx + u / 3 * cell)} ${f(cy + v / 3 * cell)}`;
      d += r() < 0.5 ? `M ${P(0, a)} L ${P(3, b)} ` : `M ${P(a, 0)} L ${P(c, 3)} `;
    }
  }
  return `<path d="${d}" fill="none" stroke="${color}" stroke-width="${f(sw)}" stroke-linecap="round"/><path d="${d}" fill="none" stroke="#fff" stroke-opacity=".55" stroke-width="${f(sw * 0.35)}" stroke-linecap="round"/>`;
}
const NEON = ['#ff2bd6', '#21e6ff', '#ffb020', '#8f5bff', '#ff3b6b', '#3dffb5'];
// Rain: thin slanted streaks.
function rain(seed, n, { slant = 0.12, len = [18, 70], op = [0.06, 0.3], color = '#cfe6ff' } = {}) {
  const r = rng(seed);
  let d = '';
  const groups = [[], [], []];
  for (let i = 0; i < n; i++) {
    const x = r() * (W + 200) - 100, y = r() * H, L = len[0] + r() * (len[1] - len[0]);
    groups[Math.floor(r() * 3)].push(`M ${f(x)} ${f(y)} l ${f(-L * slant)} ${f(L)}`);
  }
  return groups.map((g, i) => `<path d="${g.join(' ')}" stroke="${color}" stroke-width="${1 + i * 0.4}" opacity="${f(op[0] + (op[1] - op[0]) * i / 2)}" fill="none" stroke-linecap="round"/>`).join('');
}
// A ripple and a stretch for a reflection on wet ground or water.
const wetDef = (id, seed, sd = '2 9', scale = 30) => `<filter id="${id}" ${full}><feTurbulence type="fractalNoise" baseFrequency="0.003 0.07" numOctaves="2" seed="${seed}" result="t"/>
    <feDisplacementMap in="SourceGraphic" in2="t" scale="${scale}" xChannelSelector="R" yChannelSelector="G"/><feGaussianBlur stdDeviation="${sd}"/></filter>`;
const vignette = (op = 0.55) => `<radialGradient id="vig" cx="${W / 2}" cy="${H / 2}" r="${W * 0.62}" gradientUnits="userSpaceOnUse"><stop offset=".55" stop-color="#000" stop-opacity="0"/><stop offset="1" stop-color="#000" stop-opacity="${op}"/></radialGradient>`;
const vig = `<rect width="${W}" height="${H}" fill="url(#vig)"/>`;

// ---------- A city of towers in the rain ----------
function neon() {
  const hz = 1140;
  const r = rng(101);
  const signs = [];
  const layer = (seed, color, hMin, hMax, wMin, wMax, lit, signP, edge) => {
    const rr = rng(seed);
    let shapes = '', windows = '';
    for (let x = -80; x < W + 80;) {
      const w = wMin + rr() * (wMax - wMin);
      const side = Math.abs(x + w / 2 - W / 2) / (W / 2);
      const h = (hMin + rr() * (hMax - hMin)) * (1 + edge * side * side), top = hz - h;
      shapes += `<rect x="${f(x)}" y="${f(top)}" width="${f(w)}" height="${f(h + 6)}"/>`;
      const kind = rr();
      if (kind < 0.2) shapes += `<rect x="${f(x + w / 2 - 2)}" y="${f(top - 60 - rr() * 90)}" width="4" height="160"/>`;
      else if (kind < 0.36) shapes += `<rect x="${f(x + w * 0.15)}" y="${f(top - 34)}" width="${f(w * 0.7)}" height="36"/><rect x="${f(x + w * 0.3)}" y="${f(top - 58)}" width="${f(w * 0.4)}" height="26"/>`;
      const cols = Math.max(2, Math.floor((w - 12) / 14)), rows = Math.floor((h - 30) / 18);
      const tint = NEON[Math.floor(rr() * NEON.length)];
      for (let cy = 0; cy < rows; cy++) {
        if (rr() < 0.25) continue;
        for (let cx = 0; cx < cols; cx++) {
          if (rr() > lit) continue;
          windows += `<rect x="${f(x + 8 + cx * 14)}" y="${f(top + 16 + cy * 18)}" width="7" height="9" fill="${rr() < 0.7 ? tint : '#ffe2b0'}" opacity="${f(0.25 + rr() * 0.5)}"/>`;
        }
      }
      if (rr() < signP) {
        const vertical = rr() < 0.7, c = NEON[Math.floor(rr() * NEON.length)];
        const sw = vertical ? 38 + rr() * 40 : Math.min(w * 0.9, 120 + rr() * 160), sh = vertical ? 160 + rr() * 300 : 44 + rr() * 30;
        const sx = vertical ? (rr() < 0.5 ? x - sw * 0.55 : x + w - sw * 0.45) : x + (w - sw) / 2;
        const sy = Math.min(hz - sh - 60, top + 40 + rr() * Math.max(10, h * 0.5));
        signs.push({ x: sx, y: sy, w: sw, h: sh, c, vertical, seed: Math.floor(rr() * 1e6), far: wMin < 60 });
      }
      x += w + rr() * 10;
    }
    return `<g fill="${color}">${shapes}</g><g>${windows}</g>`;
  };
  const far = layer(5, '#2b1a55', 240, 620, 46, 110, 0.07, 0.12, 0.3);
  const mid = layer(11, '#1a1038', 320, 760, 70, 150, 0.12, 0.35, 0.5);
  const near = layer(23, '#0b0719', 200, 640, 110, 220, 0.16, 0.6, 1.05);
  const drawSigns = which => signs.filter(which).map(s => {
    const rr = rng(s.seed);
    return `<g><rect x="${f(s.x)}" y="${f(s.y)}" width="${f(s.w)}" height="${f(s.h)}" rx="4" fill="#0a0614" fill-opacity=".85" stroke="${s.c}" stroke-width="${s.far ? 2 : 3}"/>${glyphs(rr, s.x + 6, s.y + 6, s.w - 12, s.h - 12, s.c, s.vertical, s.far ? 2.5 : 3.6)}</g>`;
  }).join('');
  const farSigns = `<g filter="url(#glow)" opacity=".7">${drawSigns(s => s.far)}</g>`;
  const nearSigns = `<g filter="url(#glow)">${drawSigns(s => !s.far)}</g>`;
  let lights = '';
  for (let i = 0; i < 46; i++) {
    const x = r() * W, red = r() < 0.5, y = hz - 4 - r() * 8;
    lights += `<circle cx="${f(x)}" cy="${f(y)}" r="${f(2 + r() * 2.5)}" fill="${red ? '#ff4060' : '#fff2d6'}"/>`;
  }
  const scene = `${far}${farSigns}<rect y="380" width="${W}" height="${hz - 380}" fill="url(#fog1)" filter="url(#mist1)"/>${mid}<rect y="600" width="${W}" height="${hz - 600}" fill="url(#fog2)" filter="url(#mist2)"/>${near}${nearSigns}`;
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#05020f"/><stop offset=".5" stop-color="#160a36"/><stop offset=".85" stop-color="#3d1160"/><stop offset="1" stop-color="#6a1a70"/></linearGradient>
  <radialGradient id="glowsky" cx="1200" cy="${hz}" r="1200" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff3fb0" stop-opacity=".5"/><stop offset=".45" stop-color="#6a2cff" stop-opacity=".18"/><stop offset="1" stop-color="#6a2cff" stop-opacity="0"/></radialGradient>
  ${glowFull('glow', 9)}
  ${band('fog1', '#c04cff', 0.5, 380, hz)}${mist('mist1', 12, '0.0012 0.01', 2.2)}
  ${band('fog2', '#ff4fb8', 0.4, 600, hz)}${mist('mist2', 19, '0.0014 0.012', 2.2)}
  <linearGradient id="street" x1="0" y1="${hz}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#160a2a"/><stop offset="1" stop-color="#040208"/></linearGradient>
  ${wetDef('wet', 7, '2 12', 40)}
  ${fade('reflfade', '#fff', 0.85, 0.1, hz, H)}
  <mask id="reflmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#reflfade)"/></mask>
  <filter id="lightglow" x="-200%" y="-200%" width="500%" height="500%"><feGaussianBlur stdDeviation="5" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  <filter id="soft" ${full}><feGaussianBlur stdDeviation="1.2"/></filter>
  ${vignette(0.5)}
  ${grainDef}`;
  const body = `<rect width="${W}" height="${hz}" fill="url(#sky)"/>
${stars(80, 61, 420)}
<rect width="${W}" height="${hz}" fill="url(#glowsky)"/>
${scene}
<g filter="url(#lightglow)">${lights}</g>
<rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#street)"/>
<g mask="url(#reflmask)"><g filter="url(#wet)" transform="translate(0 ${2 * hz}) scale(1 -1)" opacity=".75">${scene}<rect width="${W}" height="${hz}" fill="url(#glowsky)"/></g></g>
<g filter="url(#soft)">${rain(31, 1500)}</g>
${rain(37, 90, { len: [90, 180], op: [0.05, 0.14], slant: 0.12 })}
${vig}
${grain}`;
  return svg(defs, body);
}

// ---------- A sun over a grid ----------
function synthwave() {
  const hz = 930, sx = 1200, sy = 690, R = 360;
  let gaps = '';
  for (let k = 0, y = sy - 30; y < sy + R; k++) { const h = 5 + k * 3.2; gaps += `<rect x="${sx - R - 10}" y="${f(y)}" width="${2 * R + 20}" height="${f(h)}" fill="#000"/>`; y += h + 34 - k * 2.2; }
  // mountains lower in the middle, so the sun stands free
  const shape = (seed, base, amp, open) => {
    const pts = line(seed, { scale: 260, rough: 0.58, octaves: 5, step: 12 }).map(([x, v]) => {
      const side = Math.min(1, Math.abs(x - sx) / 1100);
      return [x, base - (Math.abs(v) * 0.8 + 0.25) * amp * (open + (1 - open) * side ** 1.3)];
    });
    return pts;
  };
  const back = shape(4, hz, 380, 0.18), front = shape(9, hz, 240, 0.1);
  const poly = pts => `M -40 ${hz + 2} ` + pts.map(([x, y]) => `L ${x} ${f(y)}`).join(' ') + ` L ${W + 40} ${hz + 2} Z`;
  const contour = (pts, k) => 'M ' + pts.map(([x, y]) => `${x} ${f(hz - (hz - y) * k)}`).join(' L ');
  let grid = '';
  for (let k = 0, y = hz + 4; y < H + 40; k++) { grid += `M -40 ${f(y)} H ${W + 40} `; y += 6 + k * k * 0.9 + k * 3; }
  for (let k = -40; k <= 40; k++) grid += `M ${sx} ${hz} L ${sx + k * 150} ${H + 400} `;
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#07021a"/><stop offset=".4" stop-color="#22093f"/><stop offset=".72" stop-color="#6a1365"/><stop offset=".9" stop-color="#d42f78"/><stop offset="1" stop-color="#ff7a5a"/></linearGradient>
  <linearGradient id="sun" x1="0" y1="${sy - R}" x2="0" y2="${sy + R}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff38a"/><stop offset=".35" stop-color="#ffc24a"/><stop offset=".65" stop-color="#ff6a5a"/><stop offset="1" stop-color="#ff1f8e"/></linearGradient>
  <radialGradient id="sunglow" cx="${sx}" cy="${sy}" r="1000" gradientUnits="userSpaceOnUse"><stop offset=".3" stop-color="#ff5a9a" stop-opacity=".55"/><stop offset=".6" stop-color="#b02aa0" stop-opacity=".18"/><stop offset="1" stop-color="#b02aa0" stop-opacity="0"/></radialGradient>
  <mask id="sunmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><circle cx="${sx}" cy="${sy}" r="${R}" fill="#fff"/>${gaps}</mask>
  <linearGradient id="mback" x1="0" y1="${hz - 400}" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#3a0f5e"/><stop offset="1" stop-color="#150530"/></linearGradient>
  <linearGradient id="mfront" x1="0" y1="${hz - 260}" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1d0738"/><stop offset="1" stop-color="#0a0218"/></linearGradient>
  <linearGradient id="floor" x1="0" y1="${hz}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#2a0640"/><stop offset=".3" stop-color="#12031f"/><stop offset="1" stop-color="#05010c"/></linearGradient>
  ${fade('gridfade', '#fff', 0.05, 1, hz, hz + 420)}
  <mask id="gridmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#gridfade)"/></mask>
  <radialGradient id="sunrefl" cx="${sx}" cy="${hz}" r="1" gradientTransform="translate(${sx} ${hz}) scale(420 380) translate(${-sx} ${-hz})" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff7aa8" stop-opacity=".55"/><stop offset="1" stop-color="#ff2f8e" stop-opacity="0"/></radialGradient>
  ${glowFull('glow', 7)}
  ${glowFull('glowsoft', 4)}
  <filter id="haze" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0006 0.012" numOctaves="3" seed="8"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.15  0 0 0 0 0.02  0 0 0 0 0.25  4 0 0 0 -2.3"/></filter>
  ${grainDef}`;
  const body = `<rect width="${W}" height="${hz}" fill="url(#sky)"/>
${stars(380, 23, 620)}
<rect width="${W}" height="${hz}" fill="url(#sunglow)"/>
<rect width="${W}" height="${hz}" fill="url(#sun)" mask="url(#sunmask)"/>
<rect y="${sy - 40}" width="${W}" height="${hz - sy + 40}" filter="url(#haze)" opacity=".8"/>
<path d="${poly(back)}" fill="url(#mback)"/>
<g fill="none" stroke="#ff4fd8" stroke-width="2" opacity=".45" filter="url(#glowsoft)"><path d="${contour(back, 0.7)}"/><path d="${contour(back, 0.42)}"/><path d="${contour(back, 0.18)}"/></g>
<path d="${'M ' + back.map(([x, y]) => `${x} ${f(y)}`).join(' L ')}" fill="none" stroke="#ff7ae6" stroke-width="3" filter="url(#glow)"/>
<path d="${poly(front)}" fill="url(#mfront)"/>
<g fill="none" stroke="#38e8ff" stroke-width="2" opacity=".4" filter="url(#glowsoft)"><path d="${contour(front, 0.6)}"/><path d="${contour(front, 0.3)}"/></g>
<path d="${'M ' + front.map(([x, y]) => `${x} ${f(y)}`).join(' L ')}" fill="none" stroke="#5cf0ff" stroke-width="3" filter="url(#glow)"/>
<rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#floor)"/>
<rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#sunrefl)"/>
<g mask="url(#gridmask)"><path d="${grid}" fill="none" stroke="#ff3fe0" stroke-width="2.4" filter="url(#glow)"/></g>
<rect y="${hz - 2}" width="${W}" height="4" fill="#ffd0f0" filter="url(#glow)"/>
${grain}`;
  return svg(defs, body);
}

// ---------- A night alley of signs ----------
function alley() {
  const VX = 1200, VY = 690, F = 900, XW = 1.5, GY = 1.0;
  const P = (X, Y, Z) => [VX + X * F / Z, VY + Y * F / Z];
  const pt = p => `${f(p[0])} ${f(p[1])}`;
  const quad = (a, b, c, d) => `M ${pt(a)} L ${pt(b)} L ${pt(c)} L ${pt(d)} Z`;
  const Z0 = 0.55, Z1 = 15;
  const r = rng(211);
  // blade signs out of both walls, facing us; flat signs on the walls; windows; cables
  const blades = [];
  for (let z = 2.1; z < Z1 - 0.5; z *= 1.12 + r() * 0.1) {
    const left = r() < 0.5, ws = 0.32 + r() * 0.3, vertical = r() < 0.75;
    const top = -4.2 + r() * 3.2, hs = vertical ? 1.2 + r() * 1.8 : 0.4 + r() * 0.3;
    blades.push({ z, left, ws: vertical ? ws : ws * 1.8, top, hs, vertical, c: NEON[Math.floor(r() * NEON.length)], seed: Math.floor(r() * 1e6) });
    if (r() < 0.45) blades.push({ z: z * 1.03, left: !left, ws: 0.3 + r() * 0.25, top: -4 + r() * 2.6, hs: 1 + r() * 1.6, vertical: true, c: NEON[Math.floor(r() * NEON.length)], seed: Math.floor(r() * 1e6) });
  }
  blades.sort((a, b) => b.z - a.z);
  const signsAt = mirror => blades.map(b => {
    const x0 = b.left ? -XW : XW, x1 = b.left ? -XW + b.ws : XW - b.ws;
    const yA = mirror ? 2 * GY - b.top : b.top, yB = mirror ? 2 * GY - (b.top + b.hs) : b.top + b.hs;
    const [ax, ay] = P(Math.min(x0, x1), Math.min(yA, yB), b.z), [bx, by] = P(Math.max(x0, x1), Math.max(yA, yB), b.z);
    const w = bx - ax, h = by - ay, s = F / b.z;
    const rr = rng(b.seed);
    const sw = Math.max(1.2, s * 0.012);
    const arm = `<rect x="${f(b.left ? P(-XW, 0, b.z)[0] : bx)}" y="${f(mirror ? by - s * 0.03 : ay)}" width="${f(Math.abs(b.left ? ax - P(-XW, 0, b.z)[0] : P(XW, 0, b.z)[0] - bx) + 1)}" height="${f(s * 0.03)}" fill="#0a0812"/>`;
    return `${arm}<g filter="url(#glow)"><rect x="${f(ax)}" y="${f(ay)}" width="${f(w)}" height="${f(h)}" rx="${f(s * 0.02)}" fill="#0b0716" fill-opacity=".9" stroke="${b.c}" stroke-width="${f(sw * 1.4)}"/>${glyphs(rr, ax + w * 0.12, ay + Math.min(w, h) * 0.12, w * 0.76, h - Math.min(w, h) * 0.24, b.c, b.vertical, sw * 1.6)}</g>`;
  }).join('');
  // the walls: lit by the signs near them
  const wallL = quad(P(-XW, -14, Z0), P(-XW, -14, Z1), P(-XW, GY, Z1), P(-XW, GY, Z0));
  const wallR = quad(P(XW, -14, Z0), P(XW, -14, Z1), P(XW, GY, Z1), P(XW, GY, Z0));
  const ground = quad(P(-XW, GY, Z0), P(-XW, GY, Z1), P(XW, GY, Z1), P(XW, GY, Z0));
  let windows = '', lightsOnWall = '', boxes = '', flat = '';
  let facade = '';
  for (let z = Z0, k = 0; z < Z1; z *= 1.28 + r() * 0.2, k++) {
    for (const X of [-XW, XW]) {
      if (k % 2) facade += `<path d="${quad(P(X, -14, z), P(X, -14, z * 1.3), P(X, GY, z * 1.3), P(X, GY, z))}" fill="#000" opacity="${f(0.12 + r() * 0.15)}"/>`;
      facade += `<path d="M ${pt(P(X, -14, z))} L ${pt(P(X, GY, z))}" stroke="#07050c" stroke-width="${f(Math.max(1, F / z * 0.03))}"/>`;
    }
  }
  for (const X of [-XW, XW]) for (const y of [-0.35, -3.4, -6.6, -9.8]) facade += `<path d="M ${pt(P(X, y, Z0))} L ${pt(P(X, y, Z1))}" stroke="#05030a" stroke-width="3" opacity=".8"/>`;
  for (const X of [-XW * 0.86, XW * 0.86]) facade += `<path d="${quad(P(X, GY - 0.12, Z0), P(X, GY - 0.12, Z1), P(X * 1.17, GY - 0.12, Z1), P(X * 1.17, GY - 0.12, Z0))}" fill="#1a1028"/>`;
  for (let z = 0.9; z < Z1; z *= 1.12) {
    for (const X of [-XW, XW]) {
      for (let y = -9; y < -0.8; y += 0.9) {
        if (r() < 0.72) continue;
        const z2 = z * 1.04, y2 = y + 0.45;
        const c = r() < 0.6 ? '#ffb86a' : NEON[Math.floor(r() * NEON.length)];
        windows += `<path d="${quad(P(X, y, z), P(X, y, z2), P(X, y2, z2), P(X, y2, z))}" fill="${c}" opacity="${f(0.12 + r() * 0.35)}"/>`;
      }
      if (r() < 0.6) { const y = -0.2 - r() * 2.5, z2 = z * 1.06; boxes += `<path d="${quad(P(X, y, z), P(X, y, z2), P(X, y + 0.5, z2), P(X, y + 0.5, z))}" fill="#14101f"/>`; }
      if (r() < 0.35) {
        const y = -2.6 - r() * 3, z2 = z * (1.25 + r() * 0.3), c = NEON[Math.floor(r() * NEON.length)];
        flat += `<path d="${quad(P(X, y, z), P(X, y, z2), P(X, y + 0.9, z2), P(X, y + 0.9, z))}" fill="${c}" fill-opacity=".12" stroke="${c}" stroke-width="${f(Math.max(1.5, F / z * 0.01))}"/>`;
        for (let k = 1; k < 3; k++) flat += `<path d="M ${pt(P(X, y + k * 0.3, z * 1.04))} L ${pt(P(X, y + k * 0.3, z2 / 1.04))}" stroke="${c}" stroke-width="${f(Math.max(1.2, F / z * 0.008))}"/>`;
      }
    }
  }
  blades.forEach(b => { const [x, y] = P(b.left ? -XW : XW, b.top + b.hs / 2, b.z); lightsOnWall += `<circle cx="${f(x)}" cy="${f(y)}" r="${f(F / b.z * 1.4)}" fill="${b.c}" opacity=".16"/>`; });
  let cables = '', bulbs = '';
  for (let z = 1.1; z < Z1; z *= 1.35 + r() * 0.3) {
    const y = -5.5 + r() * 3, sag = 0.3 + r() * 0.6, a = P(-XW, y, z), b = P(XW, y + (r() - 0.5) * 0.8, z), m = P(0, y + sag * 2, z);
    cables += `<path d="M ${pt(a)} Q ${pt(m)} ${pt(b)}" fill="none" stroke="#06040c" stroke-width="${f(Math.max(1, F / z * 0.012))}"/>`;
    if (r() < 0.45) for (let t = 0.08; t < 0.95; t += 0.09) {
      const x = (1 - t) ** 2 * a[0] + 2 * t * (1 - t) * m[0] + t * t * b[0], yy = (1 - t) ** 2 * a[1] + 2 * t * (1 - t) * m[1] + t * t * b[1];
      bulbs += `<circle cx="${f(x)}" cy="${f(yy + F / z * 0.04)}" r="${f(Math.max(1.5, F / z * 0.025))}" fill="#ffd48a"/>`;
    }
  }
  const signs = signsAt(false), mirrored = signsAt(true);
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${VY + 80}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#0a0618"/><stop offset=".6" stop-color="#3a1456"/><stop offset="1" stop-color="#ff5aa0"/></linearGradient>
  <radialGradient id="end" cx="${VX}" cy="${VY}" r="520" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ffd0e8" stop-opacity=".9"/><stop offset=".15" stop-color="#ff6ab8" stop-opacity=".55"/><stop offset=".5" stop-color="#7a2aff" stop-opacity=".18"/><stop offset="1" stop-color="#7a2aff" stop-opacity="0"/></radialGradient>
  <linearGradient id="wallL" x1="0" y1="0" x2="${VX}" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#0c0814"/><stop offset=".8" stop-color="#1c1030"/><stop offset="1" stop-color="#40205a"/></linearGradient>
  <linearGradient id="wallR" x1="${W}" y1="0" x2="${VX}" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#0c0814"/><stop offset=".8" stop-color="#1a1030"/><stop offset="1" stop-color="#3c2058"/></linearGradient>
  <linearGradient id="ground" x1="0" y1="${H}" x2="0" y2="${VY}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#07050d"/><stop offset="1" stop-color="#2a1640"/></linearGradient>
  <filter id="brick" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.02 0.05" numOctaves="3" seed="4"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0  0 0 0 0 0  0 0 0 0 0  2.2 0 0 0 -0.9"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  <filter id="wallglow" ${full}><feGaussianBlur stdDeviation="60"/></filter>
  ${glowFull('glow', 8)}
  <filter id="bulb" ${full}><feGaussianBlur stdDeviation="3" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  ${wetDef('wet', 15, '1.5 8', 28)}
  <filter id="puddles" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0035 0.012" numOctaves="3" seed="27"/>
    <feColorMatrix type="matrix" values="0 0 0 0 1  0 0 0 0 1  0 0 0 0 1  4 0 0 0 -1.6"/></filter>
  <clipPath id="groundclip"><path d="${ground}"/></clipPath>
  <mask id="puddlemask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect width="${W}" height="${H}" filter="url(#puddles)"/></mask>
  <filter id="steam" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.002 0.006" numOctaves="4" seed="33" result="n"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 1  0 0 0 0 0.75  0 0 0 0 0.92  2.4 0 0 0 -1.3"/></filter>
  ${band('steamband', '#fff', 0.9, VY - 220, VY + 420)}
  <mask id="steammask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${VY - 220}" width="${W}" height="640" fill="url(#steamband)"/></mask>
  ${vignette(0.6)}
  ${grainDef}`;
  const farCity = (() => {
    const rr = rng(5); let d = '';
    for (let x = VX - 120; x < VX + 120; x += 10 + rr() * 16) { const h = 60 + rr() * 260; d += `<rect x="${f(x)}" y="${f(VY + 50 - h)}" width="${f(8 + rr() * 14)}" height="${f(h)}"/>`; }
    return `<g fill="#2a1240" opacity=".8">${d}</g>`;
  })();
  const body = `<rect width="${W}" height="${H}" fill="url(#sky)"/>
${farCity}
<rect width="${W}" height="${H}" fill="url(#end)"/>
<path d="${wallL}" fill="url(#wallL)"/><path d="${wallR}" fill="url(#wallR)"/>
<path d="${wallL}" filter="url(#brick)" opacity=".5"/><path d="${wallR}" filter="url(#brick)" opacity=".5"/>
<g filter="url(#wallglow)">${lightsOnWall}</g>
${facade}${windows}${boxes}
<g filter="url(#glow)">${flat}</g>
<path d="${ground}" fill="url(#ground)"/>
<g clip-path="url(#groundclip)"><g mask="url(#puddlemask)"><g filter="url(#wet)" opacity=".85"><rect width="${W}" height="${H}" fill="url(#end)" transform="translate(0 ${2 * VY + 112}) scale(1 -1)"/>${mirrored}</g></g></g>
<g mask="url(#steammask)"><rect width="${W}" height="${H}" filter="url(#steam)" opacity=".22"/></g>
${signs}
${cables}
<g filter="url(#bulb)">${bulbs}</g>
${rain(53, 500, { op: [0.04, 0.16], slant: 0.05 })}
${vig}
${grain}`;
  return svg(defs, body);
}

// ---------- Cars: two shapes of our own, no make ----------
// In units of a car 1000 long, the ground at y = 0, the front to the right; the wheels stand at x = 200 and 800, radius 68.
const GT = {
  body: `M 26 -40 C 18 -70 16 -118 24 -140 L 60 -152 C 130 -160 200 -168 270 -186 C 340 -228 420 -252 520 -256 C 590 -258 640 -250 680 -232
    C 730 -205 780 -178 840 -160 C 900 -146 950 -136 982 -118 C 1000 -106 1004 -84 994 -60 L 964 -42 L 876 -40 A 82 82 0 1 0 724 -40 L 276 -40 A 82 82 0 1 0 124 -40 Z`,
  top: 'M 24 -140 L 60 -152 C 130 -160 200 -168 270 -186 C 340 -228 420 -252 520 -256 C 590 -258 640 -250 680 -232 C 730 -205 780 -178 840 -160 C 900 -146 950 -136 982 -118 C 1000 -106 1004 -84 994 -60',
  glass: 'M 312 -192 C 370 -226 440 -242 520 -244 C 585 -245 628 -238 660 -224 L 728 -188 C 610 -182 430 -182 312 -192 Z',
  crease: 'M 60 -118 C 300 -132 700 -130 984 -110',
  intake: 'M 340 -120 C 392 -108 428 -86 440 -58 L 372 -60 C 362 -82 352 -102 340 -120 Z',
  head: 'M 922 -132 C 956 -130 984 -120 997 -102 L 978 -100 C 962 -112 944 -120 922 -126 Z',
  tail: 'M 20 -132 L 62 -146 L 64 -134 L 22 -122 Z',
  mirror: 'M 690 -206 L 724 -214 L 730 -198 L 700 -194 Z',
  wheels: [200, 800],
};
const WEDGE = {
  body: `M 24 -40 L 18 -146 L 250 -160 L 360 -232 L 592 -238 L 736 -170 L 990 -124 L 1004 -100 L 998 -58 L 966 -40 L 868 -40 A 82 82 0 1 0 712 -40 L 288 -40 A 82 82 0 1 0 132 -40 Z`,
  top: 'M 18 -146 L 250 -160 L 360 -232 L 592 -238 L 736 -170 L 990 -124 L 1004 -100',
  glass: 'M 300 -170 L 372 -222 L 584 -226 L 708 -170 Z',
  wing: 'M 22 -176 L 170 -182 L 172 -170 L 24 -164 Z M 60 -166 L 66 -150 L 76 -150 L 74 -166 Z M 140 -168 L 144 -156 L 154 -156 L 152 -168 Z',
  louvers: [0, 1, 2, 3, 4, 5].map(i => `M ${318 + i * 16} -${206 - i * 6} L ${330 + i * 16} -${174}`).join(' '),
  stripe: 'M 22 -112 L 998 -96',
  head: 'M 940 -132 L 994 -122',
  tail: 'M 20 -128 L 250 -136 L 250 -124 L 21 -116 Z',
  wheels: [210, 790],
};
// A wheel: the tyre, a rim of spokes (or of fins, retro), the cap.
function wheel(cx, retro, rimColor) {
  let spokes = '';
  const n = retro ? 18 : 5;
  for (let i = 0; i < n; i++) {
    const a = i / n * Math.PI * 2 + 0.3;
    spokes += retro ? `M ${f(cx + Math.cos(a) * 14)} ${f(-68 + Math.sin(a) * 14)} L ${f(cx + Math.cos(a + 0.3) * 44)} ${f(-68 + Math.sin(a + 0.3) * 44)} `
      : `M ${f(cx + Math.cos(a - 0.12) * 12)} ${f(-68 + Math.sin(a - 0.12) * 12)} L ${f(cx + Math.cos(a - 0.08) * 44)} ${f(-68 + Math.sin(a - 0.08) * 44)} L ${f(cx + Math.cos(a + 0.08) * 44)} ${f(-68 + Math.sin(a + 0.08) * 44)} L ${f(cx + Math.cos(a + 0.12) * 12)} ${f(-68 + Math.sin(a + 0.12) * 12)} Z `;
  }
  return `<circle cx="${cx}" cy="-68" r="68" fill="#07050b"/><circle cx="${cx}" cy="-68" r="48" fill="#16131e"/>
    <path d="${spokes}" ${retro ? `fill="none" stroke="${rimColor}" stroke-width="3" stroke-opacity=".55"` : `fill="${rimColor}" fill-opacity=".5"`}/>
    <circle cx="${cx}" cy="-68" r="48" fill="none" stroke="${rimColor}" stroke-opacity=".6" stroke-width="2.5"/><circle cx="${cx}" cy="-68" r="9" fill="${rimColor}" fill-opacity=".6"/>`;
}

// ---------- A sports car on the coast road at dusk ----------
function roadster() {
  const hz = 860, sx = 1720, road = 1236, carX = 905, s = 0.6;
  const headland = (seed, x0, x1, base, amp, rise) => {
    const pts = line(seed, { scale: 300, rough: 0.55, step: 10 }).filter(([x]) => x >= x0 - 10 && x <= x1 + 10).map(([x, v]) => {
      const t = rise > 0 ? (x1 - x) / (x1 - x0) : (x - x0) / (x1 - x0);
      return [x, base - amp * Math.max(0, t) ** 0.7 * (0.75 + v * 0.35)];
    });
    return `M ${x0} ${hz + 2} ` + pts.map(([x, y]) => `L ${x} ${f(Math.min(y, hz + 2))}`).join(' ') + ` L ${x1} ${hz + 2} Z`;
  };
  let posts = '';
  for (let x = -20; x < W + 40; x += 88) posts += `M ${x} ${road - 70} V ${road - 34} `;
  let dashes = '';
  for (let x = -20; x < W + 40; x += 150) dashes += `M ${x} ${road + 6} H ${x + 80} `;
  const car = `<g transform="translate(${carX} ${road + 10}) scale(${s})">
    <ellipse cx="500" cy="2" rx="560" ry="26" fill="#000" opacity=".55" filter="url(#carshadow)"/>
    <path d="M 994 -96 L 1700 -30 L 1700 40 L 990 -78 Z" fill="url(#beam)"/>
    <path d="${GT.body}" fill="url(#paint)"/>
    <g clip-path="url(#carclip)"><rect x="0" y="-150" width="1000" height="60" fill="url(#sheen)"/><rect x="0" y="-270" width="1000" height="120" fill="url(#roofsheen)"/></g>
    <path d="${GT.glass}" fill="url(#glass)"/>
    <path d="${GT.intake}" fill="#07050b"/>
    <path d="${GT.crease}" fill="none" stroke="#ffc89a" stroke-opacity=".28" stroke-width="2.5"/>
    <path d="${GT.mirror}" fill="#140f1c"/>
    <path d="${GT.top}" fill="none" stroke="url(#rim)" stroke-width="5" stroke-linecap="round" filter="url(#rimglow)"/>
    <path d="${GT.head}" fill="#fff4dc" filter="url(#lamp)"/>
    <path d="${GT.tail}" fill="#ff3348" filter="url(#lamp)"/>
    ${GT.wheels.map(x => wheel(x, false, '#d9a088')).join('')}
  </g>`;
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#16204a"/><stop offset=".38" stop-color="#4a3f84"/><stop offset=".66" stop-color="#c25f86"/><stop offset=".86" stop-color="#ff9a6c"/><stop offset="1" stop-color="#ffd294"/></linearGradient>
  <radialGradient id="sunglow" cx="${sx}" cy="${hz}" r="1000" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff2c8" stop-opacity=".95"/><stop offset=".07" stop-color="#ffd08a" stop-opacity=".7"/><stop offset=".35" stop-color="#ff8a6a" stop-opacity=".22"/><stop offset="1" stop-color="#ff8a6a" stop-opacity="0"/></radialGradient>
  <linearGradient id="sea" x1="0" y1="${hz}" x2="0" y2="${road}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#8a5f8c"/><stop offset=".2" stop-color="#4c4278"/><stop offset="1" stop-color="#222a58"/></linearGradient>
  <radialGradient id="path" cx="${sx}" cy="${hz}" r="1" gradientTransform="translate(${sx} ${hz}) scale(200 420) translate(${-sx} ${-hz})" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ffe6a8"/><stop offset=".5" stop-color="#ffb070" stop-opacity=".7"/><stop offset="1" stop-color="#ff8a60" stop-opacity="0"/></radialGradient>
  <filter id="glitter" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.006 0.12" numOctaves="2" seed="8" result="n"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 0  0 0 0 0 0  0 0 0 0 0  5 0 0 0 -2.4" result="a"/><feComposite in="SourceGraphic" in2="a" operator="in"/></filter>
  <filter id="waves" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0016 0.05" numOctaves="3" seed="12"/>
    <feColorMatrix type="matrix" values="0 0 0 0 1  0 0 0 0 0.85  0 0 0 0 0.85  3 0 0 0 -1.8"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  <filter id="clouds" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0007 0.006" numOctaves="5" seed="41" result="n"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 1  0 0 0 0 0.66  0 0 0 0 0.62  3.6 0 0 0 -2.1" result="c"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 0.26  0 0 0 0 0.17  0 0 0 0 0.36  3.6 0 0 0 -2.1"/><feOffset dy="10"/><feGaussianBlur stdDeviation="3"/><feComposite in="c" operator="over"/></filter>
  ${fade('cloudfade', '#fff', 0.9, 0, 40, hz - 60)}
  <mask id="cloudmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect width="${W}" height="${hz}" fill="url(#cloudfade)"/></mask>
  <clipPath id="above"><rect width="${W}" height="${hz}"/></clipPath>
  <linearGradient id="far" x1="0" y1="600" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#7a5a92"/><stop offset="1" stop-color="#9a6a96"/></linearGradient>
  <linearGradient id="near" x1="0" y1="500" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#3d2f62"/><stop offset="1" stop-color="#4e3a6c"/></linearGradient>
  <linearGradient id="asphalt" x1="0" y1="${road - 30}" x2="0" y2="${road + 50}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#3a2c48"/><stop offset="1" stop-color="#16111f"/></linearGradient>
  <linearGradient id="bank" x1="0" y1="${road + 40}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1a1224"/><stop offset="1" stop-color="#07050b"/></linearGradient>
  <linearGradient id="paint" x1="0" y1="-260" x2="0" y2="-30" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#3a2840"/><stop offset=".45" stop-color="#1e1528"/><stop offset="1" stop-color="#0b0810"/></linearGradient>
  <linearGradient id="sheen" x1="0" y1="0" x2="1000" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff9a7a" stop-opacity="0"/><stop offset=".55" stop-color="#ffb08a" stop-opacity=".1"/><stop offset=".95" stop-color="#ffd0a0" stop-opacity=".42"/></linearGradient>
  <linearGradient id="roofsheen" x1="0" y1="-260" x2="0" y2="-150" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ffb890" stop-opacity=".3"/><stop offset="1" stop-color="#ffb890" stop-opacity="0"/></linearGradient>
  <clipPath id="carclip"><path d="${GT.body}"/></clipPath>
  <linearGradient id="glass" x1="300" y1="0" x2="740" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#2a1c34"/><stop offset=".6" stop-color="#5a3a56"/><stop offset="1" stop-color="#e48a7a"/></linearGradient>
  <linearGradient id="rim" x1="0" y1="0" x2="1000" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff8a7a" stop-opacity=".25"/><stop offset=".6" stop-color="#ffb38a" stop-opacity=".8"/><stop offset="1" stop-color="#ffe2b8"/></linearGradient>
  <linearGradient id="beam" x1="994" y1="0" x2="1700" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff2d0" stop-opacity=".45"/><stop offset="1" stop-color="#fff2d0" stop-opacity="0"/></linearGradient>
  <filter id="rimglow" x="-10%" y="-50%" width="120%" height="200%"><feGaussianBlur stdDeviation="3" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  <filter id="lamp" x="-100%" y="-200%" width="300%" height="500%"><feGaussianBlur stdDeviation="6" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  <filter id="carshadow" x="-20%" y="-200%" width="140%" height="500%"><feGaussianBlur stdDeviation="10"/></filter>
  <filter id="grass" ${full}><feTurbulence type="fractalNoise" baseFrequency="0.04 0.006" numOctaves="2" seed="3" result="t"/>
    <feDisplacementMap in="SourceGraphic" in2="t" scale="60" xChannelSelector="R" yChannelSelector="G"/></filter>
  ${grainDef}`;
  const r = rng(17);
  let birds = '';
  for (let i = 0; i < 6; i++) { const x = 560 + r() * 300, y = 360 + r() * 140, k = 6 + r() * 6; birds += `<path d="M ${f(x - k)} ${f(y - k * 0.3)} Q ${f(x - k * 0.45)} ${f(y - k * 0.55)} ${f(x)} ${f(y)} Q ${f(x + k * 0.45)} ${f(y - k * 0.55)} ${f(x + k)} ${f(y - k * 0.3)}"/>`; }
  const body = `<rect width="${W}" height="${hz}" fill="url(#sky)"/>
${stars(90, 7, 280)}
<g clip-path="url(#above)"><rect width="${W}" height="${H}" fill="url(#sunglow)"/><circle cx="${sx}" cy="${hz + 24}" r="78" fill="#fff3cf"/></g>
<g mask="url(#cloudmask)"><rect width="${W}" height="${hz}" filter="url(#clouds)" opacity=".85"/></g>
<g fill="none" stroke="#2a2040" stroke-width="2.2" stroke-linecap="round" opacity=".6">${birds}</g>
<path d="${headland(5, -40, 1050, hz, 230, 1)}" fill="url(#far)" opacity=".9"/>
<path d="${headland(9, 2050, W + 40, hz, 150, -1)}" fill="url(#far)" opacity=".8"/>
<path d="${headland(13, -40, 620, hz, 330, 1)}" fill="url(#near)"/>
<rect y="${hz}" width="${W}" height="${road - hz}" fill="url(#sea)"/>
<rect y="${hz}" width="${W}" height="${road - hz}" fill="url(#sunglow)" opacity=".5"/>
<rect y="${hz}" width="${W}" height="${road - hz}" filter="url(#waves)" opacity=".28"/>
<ellipse cx="${sx}" cy="${hz}" rx="200" ry="420" fill="url(#path)" filter="url(#glitter)"/>
<rect y="${hz - 1}" width="${W}" height="2" fill="#ffd9a0" opacity=".5"/>
<path d="${posts}" stroke="#1c1426" stroke-width="7"/>
<rect y="${road - 72}" width="${W}" height="12" fill="#2a2034"/><rect y="${road - 72}" width="${W}" height="3" fill="#ffc29a" opacity=".55"/>
<rect y="${road - 34}" width="${W}" height="${H}" fill="url(#asphalt)"/>
<path d="${dashes}" stroke="#d8b8a8" stroke-width="3" opacity=".35"/>
<rect y="${road + 44}" width="${W}" height="${H}" fill="url(#bank)"/>
<g filter="url(#grass)" fill="#08060c"><path d="M -40 ${road + 60} C 300 ${road + 30} 500 ${road + 90} 800 ${road + 70} S 1500 ${road + 40} 1900 ${road + 80} S 2300 ${road + 50} 2440 ${road + 60} V ${H + 20} H -40 Z"/></g>
${car}
${grain}`;
  return svg(defs, body);
}

// ---------- A highway at night, long exposure ----------
function trails() {
  const hz = 760, VX = 1200, F = 900, camH = 7;
  // the road on the ground in the world: X across, z away from us; it swings right and back towards the middle
  const X = z => -10 + 26 * Math.sin(z / 70);
  const P = (x, h, z) => [VX + x * F / z, hz + (camH - h) * F / z];
  const Z0 = 7, Z1 = 900, N = 320;
  const zs = Array.from({ length: N + 1 }, (_, i) => Z0 * (Z1 / Z0) ** (i / N));
  // a ribbon at the lateral offset u (metres from the middle), half thickness k, at height h, between z0 and z1
  const ribbon = (u, k, h, z0, z1, seed = 1) => {
    const rr = rng(seed), ph = rr() * 6, ss = zs.filter(z => z >= z0 && z <= z1);
    const side = sgn => ss.map(z => { const [x, y] = P(X(z) + u + Math.sin(z / 23 + ph) * 0.15 + sgn * k, h, z); return `${f(x)} ${f(y)}`; });
    const up = ss.map(z => { const [x, y] = P(X(z) + u, h + k, z); return [x, y]; }), dn = ss.map(z => { const [x, y] = P(X(z) + u, h - k, z); return [x, y]; });
    // a light seen from above: as wide as it is tall, whichever is larger on screen
    const a = side(1), b = side(-1).reverse();
    return `M ${a.join(' L ')} L ${b.join(' L ')} Z` + ` M ${up.map(p => `${f(p[0])} ${f(p[1])}`).join(' L ')} L ${dn.reverse().map(p => `${f(p[0])} ${f(p[1])}`).join(' L ')} Z`;
  };
  const r = rng(303);
  let red = '', redCore = '', white = '', whiteCore = '', amber = '';
  for (const u of [-12.2, -8.7, -5.2, -1.9]) for (let k = 0; k < 3; k++) {
    const z0 = Z0, z1 = 380 + r() * 500, uu = u + (r() - 0.5) * 0.9;
    red += `<path d="${ribbon(uu, 0.18, 0.8, z0, z1, Math.floor(r() * 1e5))}" opacity="${f(0.45 + r() * 0.5)}"/>`;
    if (k === 0) redCore += `<path d="${ribbon(uu, 0.05, 0.8, z0, z1, 3)}"/>`;
  }
  for (const u of [1.9, 5.2, 8.7, 12.2]) for (let k = 0; k < 3; k++) {
    const z0 = Z0, z1 = 360 + r() * 520, uu = u + (r() - 0.5) * 0.9;
    white += `<path d="${ribbon(uu, 0.2, 0.7, z0, z1, Math.floor(r() * 1e5))}" opacity="${f(0.4 + r() * 0.5)}"/>`;
    if (k === 0) whiteCore += `<path d="${ribbon(uu, 0.055, 0.7, z0, z1, 5)}"/>`;
  }
  for (let k = 0; k < 4; k++) { const u = (k % 2 ? -1 : 1) * (4 + r() * 8); amber += `<path d="${ribbon(u, 0.1, 3.2, Z0, 60 + r() * 200, k + 40)}" opacity=".7"/>`; }
  const strip = (u0, u1) => { const a = zs.map(z => P(X(z) + u0, 0, z)), b = zs.map(z => P(X(z) + u1, 0, z)).reverse(); return 'M ' + [...a, ...b].map(p => `${f(p[0])} ${f(p[1])}`).join(' L ') + ' Z'; };
  const roadPath = strip(-15, 15);
  const edges = strip(-14.4, -14.1) + ' ' + strip(14.1, 14.4) + ' ' + strip(-0.5, 0.5);
  let dashes = '';
  for (const u of [-10.5, -7, -3.5, 3.5, 7, 10.5]) for (let z = Z0; z < 500; z += 12) {
    const a = P(X(z) + u - 0.1, 0, z), b = P(X(z + 5) + u - 0.1, 0, z + 5), c = P(X(z + 5) + u + 0.1, 0, z + 5), d = P(X(z) + u + 0.1, 0, z);
    dashes += `M ${f(a[0])} ${f(a[1])} L ${f(b[0])} ${f(b[1])} L ${f(c[0])} ${f(c[1])} L ${f(d[0])} ${f(d[1])} Z `;
  }
  // lamps on the median, every 40 metres
  let poles = '', heads = '';
  for (let z = 50; z < 700; z += 40) {
    const s = F / z, [gx, gy] = P(X(z), 0, z), [tx, ty] = P(X(z), 11, z);
    poles += `<path d="M ${f(gx)} ${f(gy)} L ${f(tx)} ${f(ty)} M ${f(tx - 4 * s)} ${f(ty + 0.3 * s)} L ${f(tx + 4 * s)} ${f(ty + 0.3 * s)}" stroke-width="${f(Math.max(1, s * 0.22))}"/>`;
    heads += `<circle cx="${f(tx - 4 * s)}" cy="${f(ty + 0.5 * s)}" r="${f(Math.max(1.6, s * 0.3))}"/><circle cx="${f(tx + 4 * s)}" cy="${f(ty + 0.5 * s)}" r="${f(Math.max(1.6, s * 0.3))}"/>`;
  }
  const city = (() => {
    const rr = rng(8); let shapes = '', win = '';
    for (let x = 300; x < 2150;) {
      const w = 18 + rr() * 50, near = Math.abs(x - 1200) < 380, h = (near ? 60 : 20) + rr() * (near ? 220 : 110);
      shapes += `<rect x="${f(x)}" y="${f(hz - h)}" width="${f(w)}" height="${f(h + 2)}"/>`;
      for (let yy = hz - h + 6; yy < hz - 6; yy += 9) for (let xx = x + 3; xx < x + w - 4; xx += 7) if (rr() < 0.22) win += `<rect x="${f(xx)}" y="${f(yy)}" width="3" height="4"/>`;
      x += w + rr() * 6;
    }
    return `<g fill="#1a1636">${shapes}</g><g fill="#ffc87a" opacity=".7">${win}</g>`;
  })();
  const hills = ridge(line(19, { scale: 420, rough: 0.5 }), hz - 30, 90, hz + 4);
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#040818"/><stop offset=".55" stop-color="#101a44"/><stop offset=".85" stop-color="#3a2a66"/><stop offset="1" stop-color="#b0507a"/></linearGradient>
  <radialGradient id="cityglow" cx="1200" cy="${hz}" r="900" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ffab6a" stop-opacity=".55"/><stop offset=".35" stop-color="#c0508a" stop-opacity=".22"/><stop offset="1" stop-color="#c0508a" stop-opacity="0"/></radialGradient>
  <linearGradient id="land" x1="0" y1="${hz}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#141632"/><stop offset="1" stop-color="#05060e"/></linearGradient>
  <linearGradient id="asphalt" x1="0" y1="${hz}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#2a2444"/><stop offset="1" stop-color="#0d0c18"/></linearGradient>
  <filter id="terrain" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.003 0.012" numOctaves="4" seed="21"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.02  0 0 0 0 0.03  0 0 0 0 0.08  2.6 0 0 0 -1.1"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  <filter id="clouds" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0008 0.005" numOctaves="5" seed="12"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.35  0 0 0 0 0.22  0 0 0 0 0.45  3 0 0 0 -1.7"/></filter>
  ${glowFull('glow', 10)}
  ${glowFull('glowsm', 4)}
  <filter id="lampglow" ${full}><feGaussianBlur stdDeviation="9" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  ${vignette(0.45)}
  ${grainDef}`;
  const body = `<rect width="${W}" height="${hz}" fill="url(#sky)"/>
${stars(300, 77, hz - 220)}
<rect width="${W}" height="${hz}" filter="url(#clouds)" opacity=".5"/>
<rect width="${W}" height="${hz}" fill="url(#cityglow)"/>
${city}
<path d="${hills.d}" fill="#0e1026"/>
<rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#land)"/>
<rect y="${hz}" width="${W}" height="${H - hz}" filter="url(#terrain)" opacity=".8"/>
<path d="${roadPath}" fill="url(#asphalt)"/>
<g fill="#6a6888" opacity=".5"><path d="${edges}"/><path d="${dashes}"/></g>
<g fill="#ff2438" filter="url(#glow)">${red}</g><g fill="#ffc0b0" filter="url(#glowsm)">${redCore}</g>
<g fill="#ffe2a8" filter="url(#glow)">${white}</g><g fill="#fffaf0" filter="url(#glowsm)">${whiteCore}</g>
<g fill="#ffa21a" filter="url(#glowsm)">${amber}</g>
<g stroke="#07070f" fill="none">${poles}</g>
<g fill="#ffb25a" filter="url(#lampglow)">${heads}</g>
${vig}
${grain}`;
  return svg(defs, body);
}

// ---------- A wedge coupe under neon ----------
function retro() {
  const base = 1000, ground = 1262, carX = 810, s = 0.78;
  const tube = (d, c, w = 7) => `<g filter="url(#tube)"><path d="${d}" fill="none" stroke="${c}" stroke-width="${w}" stroke-linecap="round" stroke-linejoin="round"/></g><path d="${d}" fill="none" stroke="#fff" stroke-opacity=".75" stroke-width="${f(w * 0.35)}" stroke-linecap="round" stroke-linejoin="round"/>`;
  let sunLines = '';
  for (let k = 0; k < 6; k++) { const y = 470 + k * 52, hw = Math.sqrt(Math.max(0, 280 ** 2 - (y - 520) ** 2)); if (y > 520 - 280) sunLines += `M ${f(1200 - hw + 18)} ${y} H ${f(1200 + hw - 18)} `; }
  const wall = tube('M 1200 240 A 280 280 0 1 1 1199.9 240 Z', '#ff3fbf', 9)
    + tube(sunLines, '#ff8a3d', 6)
    + tube('M 420 760 L 620 400 L 820 760 Z', '#22d8ff', 7)
    + tube('M 1640 360 L 1740 470 L 1690 470 L 1800 610 L 1700 520 L 1750 520 L 1660 360', '#ffd23d', 7)
    + tube('M 1880 760 L 2160 760 M 1940 720 L 2100 720 M 2000 680 L 2040 680', '#8f6bff', 6)
    + `<rect x="180" y="250" width="84" height="420" rx="8" fill="#0b0716" stroke="#3dffb5" stroke-width="5" filter="url(#tube)"/>${glyphs(rng(71), 192, 262, 60, 396, '#3dffb5', true, 5)}`
    + `<rect x="1900" y="210" width="330" height="92" rx="8" fill="#0b0716" stroke="#ff3fbf" stroke-width="5" filter="url(#tube)"/>${glyphs(rng(73), 1914, 222, 302, 68, '#ff3fbf', false, 5)}`;
  let floorGrid = '';
  for (let k = -14; k <= 14; k++) floorGrid += `M ${1200 + k * 60} ${base} L ${1200 + k * 520} ${H + 40} `;
  for (let k = 0, y = base + 8; y < H + 20; k++) { floorGrid += `M -20 ${f(y)} H ${W + 20} `; y += 10 + k * k * 1.6 + k * 6; }
  const car = mirror => `<g transform="translate(${carX} ${ground}) scale(${s} ${mirror ? -s : s})">
    ${mirror ? '' : '<ellipse cx="500" cy="4" rx="560" ry="22" fill="#000" opacity=".6" filter="url(#carshadow)"/>'}
    <path d="${WEDGE.wing}" fill="#120e22"/>
    <path d="${WEDGE.body}" fill="url(#paint)"/>
    <g clip-path="url(#carclip)"><rect x="0" y="-122" width="1000" height="40" fill="url(#sideband)"/><rect x="0" y="-250" width="1000" height="90" fill="url(#topsheen)"/></g>
    <path d="${WEDGE.glass}" fill="url(#glass)"/>
    <path d="${WEDGE.louvers}" stroke="#0b0816" stroke-width="7"/>
    <path d="${WEDGE.stripe}" stroke="#ff3fbf" stroke-width="5" opacity=".9" filter="url(#lamp)"/>
    <path d="${WEDGE.head}" stroke="#0a0814" stroke-width="3"/>
    <path d="${WEDGE.top}" fill="none" stroke="url(#rim)" stroke-width="5" stroke-linejoin="round" filter="url(#lamp)"/>
    <path d="${WEDGE.wing}" fill="none" stroke="#ff3fbf" stroke-opacity=".6" stroke-width="2"/>
    <path d="${WEDGE.tail}" fill="#ff2a4a" filter="url(#lamp)"/>
    ${WEDGE.wheels.map(x => wheel(x, true, '#7fe8ff')).join('')}
  </g>`;
  const defs = `<linearGradient id="wall" x1="0" y1="0" x2="0" y2="${base}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#07051a"/><stop offset=".7" stop-color="#160c36"/><stop offset="1" stop-color="#26104a"/></linearGradient>
  <radialGradient id="wallglow" cx="1200" cy="560" r="1100" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff3fbf" stop-opacity=".28"/><stop offset=".5" stop-color="#5a2aff" stop-opacity=".1"/><stop offset="1" stop-color="#5a2aff" stop-opacity="0"/></radialGradient>
  <filter id="tiles" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.012 0.03" numOctaves="3" seed="9"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.6  0 0 0 0 0.5  0 0 0 0 1  2 0 0 0 -1.05"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  <linearGradient id="floor" x1="0" y1="${base}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1c0c36"/><stop offset="1" stop-color="#050310"/></linearGradient>
  ${fade('floorfade', '#fff', 0.7, 0.05, base, H)}
  <mask id="reflmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${base}" width="${W}" height="${H - base}" fill="url(#floorfade)"/></mask>
  ${fade('carfade', '#fff', 0.5, 0, ground, ground + 200)}
  <mask id="carreflmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${ground}" width="${W}" height="${H - ground}" fill="url(#carfade)"/></mask>
  ${wetDef('wet', 3, '1.5 6', 14)}
  <filter id="tube" x="-20%" y="-20%" width="140%" height="140%" color-interpolation-filters="sRGB"><feGaussianBlur stdDeviation="14" result="b"/><feGaussianBlur in="SourceGraphic" stdDeviation="4" result="c"/>
    <feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="c"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  <linearGradient id="paint" x1="0" y1="-240" x2="0" y2="-30" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#2a1c52"/><stop offset=".5" stop-color="#160f30"/><stop offset="1" stop-color="#08061a"/></linearGradient>
  <linearGradient id="sideband" x1="0" y1="0" x2="1000" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff3fbf" stop-opacity=".35"/><stop offset=".5" stop-color="#8f6bff" stop-opacity=".12"/><stop offset="1" stop-color="#22d8ff" stop-opacity=".35"/></linearGradient>
  <linearGradient id="topsheen" x1="0" y1="-250" x2="0" y2="-160" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff8ad8" stop-opacity=".35"/><stop offset="1" stop-color="#ff8ad8" stop-opacity="0"/></linearGradient>
  <clipPath id="carclip"><path d="${WEDGE.body}"/></clipPath>
  <linearGradient id="glass" x1="300" y1="0" x2="710" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1a1036"/><stop offset=".5" stop-color="#3a1f6a"/><stop offset="1" stop-color="#ff6ad0" stop-opacity=".8"/></linearGradient>
  <linearGradient id="rim" x1="0" y1="0" x2="1000" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff3fbf"/><stop offset=".5" stop-color="#c08aff"/><stop offset="1" stop-color="#22d8ff"/></linearGradient>
  <filter id="lamp" x="-20%" y="-100%" width="140%" height="300%"><feGaussianBlur stdDeviation="5" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  <filter id="carshadow" x="-20%" y="-200%" width="140%" height="500%"><feGaussianBlur stdDeviation="12"/></filter>
  <linearGradient id="haze" x1="0" y1="0" x2="0" y2="${base}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#ff7ad8" stop-opacity="0"/><stop offset="1" stop-color="#ff7ad8" stop-opacity=".12"/></linearGradient>
  ${vignette(0.55)}
  ${grainDef}`;
  const body = `<rect width="${W}" height="${base}" fill="url(#wall)"/>
<rect width="${W}" height="${base}" filter="url(#tiles)" opacity=".05"/>
<rect width="${W}" height="${base}" fill="url(#wallglow)"/>
${wall}
<rect width="${W}" height="${base}" fill="url(#haze)"/>
<rect y="${base}" width="${W}" height="${H - base}" fill="url(#floor)"/>
<g mask="url(#reflmask)"><g filter="url(#wet)" transform="translate(0 ${2 * base}) scale(1 -1)" opacity=".6">${wall}</g></g>
<path d="${floorGrid}" stroke="#8f6bff" stroke-width="1.5" opacity=".18"/>
<rect y="${base - 2}" width="${W}" height="3" fill="#ff8ad8" opacity=".35"/>
<g mask="url(#carreflmask)"><g filter="url(#wet)">${car(true)}</g></g>
${car(false)}
${vig}
${grain}`;
  return svg(defs, body);
}

// A smooth 2D value noise in octaves, about -1..1.
function noise2(seed) {
  const r = rng(seed), N = 256, T = Array.from({ length: N * N }, () => r() * 2 - 1);
  const sm = t => t * t * (3 - 2 * t);
  const at = (x, y) => {
    const i = Math.floor(x), j = Math.floor(y), u = sm(x - i), v = sm(y - j), g = (a, b) => T[((b & 255) * N) + (a & 255)];
    return (g(i, j) * (1 - u) + g(i + 1, j) * u) * (1 - v) + (g(i, j + 1) * (1 - u) + g(i + 1, j + 1) * u) * v;
  };
  return (x, y, oct = 4) => { let s = 0, a = 1, fr = 1, n = 0; for (let o = 0; o < oct; o++) { s += at(x * fr + o * 31.7, y * fr + o * 17.1) * a; n += a; a *= 0.5; fr *= 2; } return s / n; };
}
const hex = c => [parseInt(c.slice(1, 3), 16), parseInt(c.slice(3, 5), 16), parseInt(c.slice(5, 7), 16)];
const rgb = (c, k = 1, mixWith = null, m = 0) => {
  let [R, G, B] = hex(c).map(v => v * k);
  if (mixWith) { const w = hex(mixWith); R = R * (1 - m) + w[0] * m; G = G * (1 - m) + w[1] * m; B = B * (1 - m) + w[2] * m; }
  return `rgb(${[R, G, B].map(v => Math.max(0, Math.min(255, Math.round(v)))).join(',')})`;
};

// ---------- Frosted panes over colour ----------
function glass() {
  const blobs = [[380, 260, 620, '#5b7cff'], [1900, 220, 640, '#ff7ab6'], [1250, 760, 560, '#b46bff'], [2150, 1260, 680, '#ffb36b'], [300, 1300, 640, '#3fd0c9'], [1250, 1500, 520, '#ff8f8f']];
  const field = blobs.map(([x, y, r, c]) => `<circle cx="${x}" cy="${y}" r="${r}" fill="${c}"/>`).join('');
  const panes = [
    { x: 420, y: 250, w: 980, h: 640, rot: -14 },
    { x: 1150, y: 520, w: 1000, h: 660, rot: -14 },
    { x: 700, y: 900, w: 720, h: 460, rot: -14 },
    { x: 1640, y: 120, w: 520, h: 340, rot: -14 },
  ];
  const rect = p => `<rect x="${p.x}" y="${p.y}" width="${p.w}" height="${p.h}" rx="70" transform="rotate(${p.rot} ${p.x + p.w / 2} ${p.y + p.h / 2})"/>`;
  let defs = `<linearGradient id="base" x1="0" y1="0" x2="${W}" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#dfe6ff"/><stop offset=".5" stop-color="#f1e4ff"/><stop offset="1" stop-color="#ffe9dc"/></linearGradient>
  <filter id="blur" ${full}><feGaussianBlur stdDeviation="150"/></filter>
  <filter id="frost" ${full}><feGaussianBlur stdDeviation="60"/><feComponentTransfer><feFuncR type="linear" slope=".85" intercept=".2"/><feFuncG type="linear" slope=".85" intercept=".2"/><feFuncB type="linear" slope=".85" intercept=".2"/></feComponentTransfer></filter>
  <filter id="shadow" ${full}><feGaussianBlur stdDeviation="40"/></filter>
  <filter id="frostgrain" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.7" numOctaves="2" seed="5"/>
    <feColorMatrix type="matrix" values="0 0 0 0 1  0 0 0 0 1  0 0 0 0 1  0 0 0 .14 0"/></filter>
  <linearGradient id="edge" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#fff" stop-opacity=".95"/><stop offset=".4" stop-color="#fff" stop-opacity=".25"/><stop offset="1" stop-color="#fff" stop-opacity=".6"/></linearGradient>
  <linearGradient id="shine" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#fff" stop-opacity=".45"/><stop offset=".35" stop-color="#fff" stop-opacity=".08"/><stop offset="1" stop-color="#fff" stop-opacity=".02"/></linearGradient>
  <g id="field">${field}</g>
  ${grainDef}`;
  let body = `<rect width="${W}" height="${H}" fill="url(#base)"/><g filter="url(#blur)"><use href="#field"/></g>`;
  panes.forEach((p, i) => {
    defs += `<clipPath id="pane${i}">${rect(p)}</clipPath>`;
    body += `<g transform="translate(24 40)" opacity=".22" filter="url(#shadow)" fill="#3a2a6a">${rect(p)}</g>
<g clip-path="url(#pane${i})"><g filter="url(#frost)"><rect width="${W}" height="${H}" fill="url(#base)"/><g transform="translate(${-60 + i * 40} ${-40 + i * 30})"><use href="#field"/></g></g>
  <rect width="${W}" height="${H}" filter="url(#frostgrain)"/><g fill="url(#shine)">${rect(p)}</g></g>
<g fill="none" stroke="url(#edge)" stroke-width="3">${rect(p)}</g>`;
  });
  return svg(defs, body + grain);
}

// ---------- A mesh gradient ----------
function mesh() {
  const spots = [[260, 160, 760, '#ff3d7f'], [1250, 120, 620, '#ff8a3d'], [2250, 300, 780, '#ffc24a'], [700, 820, 640, '#7a3cff'], [1650, 760, 620, '#ff4fc1'],
    [250, 1400, 760, '#1fb6ff'], [1250, 1480, 700, '#3a3cff'], [2250, 1350, 720, '#00c2a8']];
  const big = `x="-900" y="-900" width="${W + 1800}" height="${H + 1800}" filterUnits="userSpaceOnUse"`;
  const defs = `<filter id="melt" ${big} color-interpolation-filters="sRGB"><feGaussianBlur stdDeviation="190" result="b"/>
    <feTurbulence type="fractalNoise" baseFrequency="0.0007" numOctaves="2" seed="9" result="t"/>
    <feDisplacementMap in="b" in2="t" scale="520" xChannelSelector="R" yChannelSelector="G"/></filter>
  <filter id="lines" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0008" numOctaves="2" seed="9" result="n"/>
    <feComponentTransfer in="n"><feFuncA type="discrete" tableValues="0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1 0 1"/></feComponentTransfer>
    <feColorMatrix type="matrix" values="0 0 0 0 1  0 0 0 0 1  0 0 0 0 1  0 0 0 1 0"/><feConvolveMatrix order="3" kernelMatrix="0 -1 0 -1 4 -1 0 -1 0"/><feGaussianBlur stdDeviation="1"/></filter>
  ${grainDef}`;
  const body = `<rect width="${W}" height="${H}" fill="#2a1460"/>
<g filter="url(#melt)"><rect x="-900" y="-900" width="${W + 1800}" height="${H + 1800}" fill="#6a2cc0"/>${spots.map(([x, y, r, c]) => `<circle cx="${x}" cy="${y}" r="${r}" fill="${c}"/>`).join('')}</g>
<rect width="${W}" height="${H}" filter="url(#lines)" opacity=".12"/>
${grain}${grain}`;
  return svg(defs, body);
}

// ---------- Liquid metal ----------
function chrome() {
  // Ribbons of chrome: each is many thin strands side by side, coloured across its width like a mirror of sky, horizon and ground;
  // the width swells and narrows along the ribbon, so it seems to twist.
  const profile = [[0, '#0d1220'], [0.08, '#5a6a8a'], [0.2, '#c8d6ee'], [0.34, '#ffffff'], [0.42, '#e8eefa'], [0.47, '#7d8aa6'], [0.5, '#141a2a'], [0.56, '#2a2440'],
    [0.66, '#6a5a8a'], [0.76, '#c9b6ff'], [0.84, '#f4ecff'], [0.92, '#7fd8ff'], [1, '#101626']];
  const colorAt = t => { for (let k = 1; k < profile.length; k++) if (t <= profile[k][0]) { const [t0, c0] = profile[k - 1], [t1, c1] = profile[k]; return rgb(c0, 1, c1, (t - t0) / (t1 - t0)); } return profile[profile.length - 1][1]; };
  const ribbons = [
    { y: 260, A: 120, k: 1 / 520, ph: 0.4, w: 220, tw: 1 / 700, tph: 0.3 },
    { y: 520, A: 170, k: 1 / 610, ph: 2.1, w: 300, tw: 1 / 820, tph: 1.6 },
    { y: 800, A: 150, k: 1 / 560, ph: 4.0, w: 340, tw: 1 / 760, tph: 2.4 },
    { y: 1080, A: 190, k: 1 / 650, ph: 1.2, w: 300, tw: 1 / 900, tph: 0.9 },
    { y: 1330, A: 140, k: 1 / 540, ph: 3.3, w: 260, tw: 1 / 680, tph: 3.0 },
  ];
  const STR = 56;
  let body = '';
  ribbons.forEach((rb, i) => {
    const xs = []; for (let x = -60; x <= W + 60; x += 16) xs.push(x);
    const yc = x => rb.y + rb.A * Math.sin(x * rb.k + rb.ph) + rb.A * 0.35 * Math.sin(x * rb.k * 2.3 + rb.ph * 1.7);
    const wd = x => rb.w * (0.07 + 0.93 * Math.abs(Math.cos(x * rb.tw + rb.tph)));
    const flip = x => Math.cos(x * rb.tw + rb.tph) < 0;
    const edge = sgn => xs.map(x => `${x} ${f(yc(x) + sgn * wd(x) / 2)}`);
    const outline = `M ${edge(-1).join(' L ')} L ${edge(1).reverse().join(' L ')} Z`;
    body += `<path d="${outline}" fill="#000" opacity=".5" filter="url(#drop)" transform="translate(0 46)"/>`;
    let strands = '';
    for (let s = 0; s < STR; s++) {
      const t0 = (s + 0.5) / STR;
      // the side that faces us changes where the ribbon turns: the profile runs the other way there
      let d = '';
      let seg = [], lastFlip = null;
      const flush = fl => { if (seg.length > 1) strands += `<path d="M ${seg.join(' L ')}" stroke="${colorAt(fl ? 1 - t0 : t0)}"/>`; seg = seg.slice(-1); };
      for (const x of xs) {
        const fl = flip(x);
        if (lastFlip !== null && fl !== lastFlip) flush(lastFlip);
        lastFlip = fl;
        seg.push(`${x} ${f(yc(x) - wd(x) / 2 + t0 * wd(x))}`);
      }
      flush(lastFlip);
    }
    body += `<g fill="none" stroke-width="${f(rb.w / STR + 4)}" stroke-linejoin="round">${strands}</g>`;
    body += `<path d="${outline}" fill="url(#gloss${i % 2})" opacity=".35"/>`;
  });
  const defs = `<linearGradient id="bg" x1="0" y1="0" x2="${W}" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1a1d2e"/><stop offset=".5" stop-color="#0b0d16"/><stop offset="1" stop-color="#1c1430"/></linearGradient>
  <radialGradient id="spot" cx="900" cy="300" r="1400" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#8fa8ff" stop-opacity=".25"/><stop offset="1" stop-color="#8fa8ff" stop-opacity="0"/></radialGradient>
  <filter id="drop" ${full}><feGaussianBlur stdDeviation="30"/></filter>
  <linearGradient id="gloss0" x1="0" y1="0" x2="${W}" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff" stop-opacity="0"/><stop offset=".3" stop-color="#fff" stop-opacity=".25"/><stop offset=".55" stop-color="#fff" stop-opacity="0"/><stop offset=".8" stop-color="#ffd6f0" stop-opacity=".2"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient>
  <linearGradient id="gloss1" x1="0" y1="0" x2="${W}" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#bfefff" stop-opacity=".2"/><stop offset=".4" stop-color="#fff" stop-opacity="0"/><stop offset=".7" stop-color="#fff" stop-opacity=".25"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient>
  ${vignette(0.5)}
  ${grainDef}`;
  return svg(defs, `<rect width="${W}" height="${H}" fill="url(#bg)"/><rect width="${W}" height="${H}" fill="url(#spot)"/>${body}${vig}${grain}`);
}

// ---------- Mountains in facets ----------
function lowpoly() {
  const cw = 78, chh = 70, cols = Math.ceil((W + 200) / cw) + 1, rows = Math.ceil((H + 200) / chh) + 1;
  const r = rng(404);
  const pts = [];
  for (let j = 0; j < rows; j++) { pts.push([]); for (let i = 0; i < cols; i++) pts[j].push([-100 + i * cw + (r() - 0.5) * cw * 0.7, -100 + j * chh + (r() - 0.5) * chh * 0.7]); }
  const tris = [];
  for (let j = 0; j < rows - 1; j++) for (let i = 0; i < cols - 1; i++) {
    const a = pts[j][i], b = pts[j][i + 1], c = pts[j + 1][i], d = pts[j + 1][i + 1];
    if ((i + j) % 2) tris.push([a, b, d], [a, d, c]); else tris.push([a, b, c], [b, d, c]);
  }
  const tri = t => `M ${t.map(p => `${f(p[0])} ${f(p[1])}`).join(' L ')} Z`;
  const L = [-0.55, -0.6, 0.58], Ll = Math.hypot(...L), light = L.map(v => v / Ll);
  const shadeOf = (t, nz, amp) => {
    const P = t.map(([x, y]) => [x, y, nz(x / 260, y / 260) * amp]);
    const u = [P[1][0] - P[0][0], P[1][1] - P[0][1], P[1][2] - P[0][2]], v = [P[2][0] - P[0][0], P[2][1] - P[0][1], P[2][2] - P[0][2]];
    let n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
    if (n[2] < 0) n = n.map(x => -x);
    const nl = Math.hypot(...n);
    return Math.max(0, (n[0] * light[0] + n[1] * light[1] + n[2] * light[2]) / nl);
  };
  // the sky: facets coloured by height, a little varied
  const skyStops = [[0, '#1b2452'], [0.22, '#3d3a7a'], [0.4, '#8a4f8e'], [0.52, '#e0727e'], [0.62, '#ffa678'], [0.7, '#ffd49a']];
  const skyAt = y => {
    const t = Math.max(0, Math.min(1, y / H));
    for (let k = 1; k < skyStops.length; k++) if (t <= skyStops[k][0]) { const [t0, c0] = skyStops[k - 1], [t1, c1] = skyStops[k]; return [c0, c1, (t - t0) / (t1 - t0)]; }
    return [skyStops[skyStops.length - 1][1], skyStops[skyStops.length - 1][1], 0];
  };
  let sky = '';
  for (const t of tris) {
    const cy = (t[0][1] + t[1][1] + t[2][1]) / 3;
    const [c0, c1, m] = skyAt(cy);
    sky += `<path d="${tri(t)}" fill="${rgb(c0, 0.97 + r() * 0.08, c1, m)}" stroke="${rgb(c0, 0.97 + r() * 0.08, c1, m)}" stroke-width=".6"/>`;
  }
  const sun = (() => { let d = ''; for (let k = 0; k < 14; k++) { const a = k / 14 * Math.PI * 2; d += `${k ? 'L' : 'M'} ${f(1640 + Math.cos(a) * 110)} ${f(470 + Math.sin(a) * 110)} `; } return d + 'Z'; })();
  const layers = [
    { base: 860, amp: 330, color: '#b9708e', seed: 4, snow: true },
    { base: 960, amp: 280, color: '#8a5888', seed: 9, snow: true },
    { base: 1080, amp: 230, color: '#5d4878', seed: 15, snow: false },
    { base: 1220, amp: 180, color: '#383a66', seed: 23, snow: false },
    { base: 1380, amp: 140, color: '#1e213f', seed: 31, snow: false },
  ];
  let defs = '';
  let body = `${sky}<path d="${sun}" fill="#fff1cf" opacity=".95"/><path d="${sun}" fill="#ffc98a" opacity=".18" transform="translate(1640 470) scale(1.7) translate(-1640 -470)"/>`;
  layers.forEach((l, k) => {
    const nz = noise2(l.seed + 100);
    const pr = line(l.seed, { step: 130, scale: 520, rough: 0.55, octaves: 4 }).map(([x, v]) => [x, l.base - (v * 0.9 + 0.35) * l.amp]);
    const yAt = x => { const i = Math.max(0, Math.min(pr.length - 2, Math.floor((x + 40) / 130))), t = (x - pr[i][0]) / 130; return pr[i][1] * (1 - t) + pr[i + 1][1] * t; };
    const d = `M -40 ${H + 10} ` + pr.map(([x, y]) => `L ${x} ${f(y)}`).join(' ') + ` L ${W + 40} ${H + 10} Z`;
    defs += `<clipPath id="l${k}"><path d="${d}"/></clipPath>`;
    const top = Math.min(...pr.map(p => p[1])) - 80;
    let g = '';
    for (const t of tris) {
      if (Math.max(t[0][1], t[1][1], t[2][1]) < top) continue;
      const cx = (t[0][0] + t[1][0] + t[2][0]) / 3, cy = (t[0][1] + t[1][1] + t[2][1]) / 3;
      const sh = shadeOf(t, nz, 240);
      const depth = (cy - yAt(cx)) / 600;
      let col = rgb(l.color, 0.55 + sh * 0.75 - Math.max(0, depth) * 0.25);
      if (l.snow && cy - yAt(cx) < 70 + nz(cx / 90, 3) * 40) col = rgb('#fbe6ea', 0.62 + sh * 0.45);
      g += `<path d="${tri(t)}" fill="${col}" stroke="${col}" stroke-width=".6"/>`;
    }
    body += `<g clip-path="url(#l${k})">${g}</g>`;
    if (k < 2) body += `<rect y="${l.base - 60}" width="${W}" height="${180}" fill="url(#mf${k})" opacity=".55"/>`;
    defs += band(`mf${k}`, '#ffd0c0', 0.35, l.base - 60, l.base + 120);
  });
  return svg(defs, body);
}

// ---------- An isometric town ----------
function blocks() {
  const a = 44, u = 22, cx = 1200, cy = -300;
  const nz = noise2(57), nz2 = noise2(61);
  const r = rng(505);
  const land = [['#7fc8d8', '#5fb0c4', '#4b98ae'], ['#f3dfb4', '#dcc596', '#c8ae7e'], ['#a8dc9a', '#88c27c', '#6ea964'], ['#8fcf86', '#6fb568', '#5a9b55'], ['#c8c1d6', '#aaa2bd', '#8f88a5'], ['#f7f5fb', '#d9d5e6', '#bdb7cf']];
  let out = '';
  const pt = (x, y) => `${f(x)} ${f(y)}`;
  for (let s = -4; s < 110; s++) {
    for (let d = -34; d <= 34; d++) {
      if ((s + d) % 2) continue;
      const i = (s + d) / 2, j = (s - d) / 2;
      const x = cx + (i - j) * a, yb = cy + (i + j) * a / 2;
      if (x < -2 * a || x > W + 2 * a || yb > H + 4 * u + a || yb < -a * 2) continue;
      const v = nz(i * 0.06, j * 0.06, 4) * 1.6 + nz2(i * 0.02, j * 0.02, 2) * 0.6;
      let h = Math.max(1, Math.round((v + 0.5) * 6));
      const water = h <= 2;
      if (water) h = 2;
      const band = water ? 0 : h <= 3 ? 1 : h <= 5 ? 2 : h <= 7 ? 3 : h <= 9 ? 4 : 5;
      const [top, left, right] = land[band];
      const y = yb - h * u;
      const T = [pt(x, y), pt(x + a, y + a / 2), pt(x, y + a), pt(x - a, y + a / 2)];
      out += `<path d="M ${T[0]} L ${T[1]} L ${T[2]} L ${T[3]} Z" fill="${top}"/>`;
      out += `<path d="M ${T[3]} L ${T[2]} L ${pt(x, y + a + h * u)} L ${pt(x - a, y + a / 2 + h * u)} Z" fill="${left}"/>`;
      out += `<path d="M ${T[2]} L ${T[1]} L ${pt(x + a, y + a / 2 + h * u)} L ${pt(x, y + a + h * u)} Z" fill="${right}"/>`;
      if (water) { out += `<path d="M ${pt(x - a * 0.5, y + a * 0.5)} L ${pt(x - a * 0.1, y + a * 0.3)}" stroke="#fff" stroke-opacity=".35" stroke-width="2"/>`; continue; }
      const k = r();
      if ((band === 2 || band === 3) && k < 0.22) {
        // a tree: a trunk and a round crown
        const tx = x + (r() - 0.5) * a * 0.5, ty = y + a / 2 + (r() - 0.5) * a * 0.3, th = 18 + r() * 14;
        out += `<rect x="${f(tx - 3)}" y="${f(ty - th)}" width="6" height="${f(th)}" fill="#8a6a5a"/><circle cx="${f(tx)}" cy="${f(ty - th - 10)}" r="${f(15 + r() * 6)}" fill="${band === 2 ? '#5fae66' : '#4f9a5c'}"/><circle cx="${f(tx - 5)}" cy="${f(ty - th - 15)}" r="7" fill="#fff" fill-opacity=".18"/>`;
      } else if (band <= 2 && band >= 1 && k < 0.34) {
        // a house: a small block with a roof
        const hw = a * 0.42, hy = y + a / 2, hh = 26;
        const roof = ['#ff8a7a', '#7a9cff', '#ffc25a', '#c58aff'][Math.floor(r() * 4)];
        out += `<path d="M ${pt(x - hw, hy)} L ${pt(x, hy + hw / 2)} L ${pt(x, hy + hw / 2 - hh)} L ${pt(x - hw, hy - hh)} Z" fill="#f4efe8"/>
          <path d="M ${pt(x, hy + hw / 2)} L ${pt(x + hw, hy)} L ${pt(x + hw, hy - hh)} L ${pt(x, hy + hw / 2 - hh)} Z" fill="#d9d2c8"/>
          <path d="M ${pt(x - hw, hy - hh)} L ${pt(x, hy + hw / 2 - hh)} L ${pt(x, hy - hh - 22)} L ${pt(x - hw, hy - hh - hw / 2 - 22 + hw / 2)} Z" fill="${roof}"/>
          <path d="M ${pt(x, hy + hw / 2 - hh)} L ${pt(x + hw, hy - hh)} L ${pt(x + hw, hy - hh - 22 + 0)} L ${pt(x, hy - hh - 22)} Z" fill="${rgb(roof, 0.82)}"/>`;
      }
    }
  }
  const defs = `<linearGradient id="bg" x1="0" y1="0" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#e9eefc"/><stop offset="1" stop-color="#f7ecf2"/></linearGradient>
  <linearGradient id="air" x1="0" y1="0" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#eef2ff" stop-opacity=".35"/><stop offset=".5" stop-color="#eef2ff" stop-opacity="0"/><stop offset="1" stop-color="#3a2a6a" stop-opacity=".12"/></linearGradient>
  ${grainDef}`;
  return svg(defs, `<rect width="${W}" height="${H}" fill="url(#bg)"/>${out}<rect width="${W}" height="${H}" fill="url(#air)"/>${grain}`);
}

// ---------- A ringed planet rising over a moon ----------
function planet() {
  const px = 1260, py = 930, PR = 540, hzc = 1215, MR = 3600, mcy = hzc + MR;
  const r = rng(606);
  let craters = '';
  for (let i = 0; i < 70; i++) {
    const x = r() * W, y = hzc + 20 + r() ** 1.6 * (H - hzc), d = (y - hzc) / (H - hzc), s = 10 + r() * 70 * (0.3 + d);
    const ry = s * (0.18 + d * 0.3);
    craters += `<ellipse cx="${f(x)}" cy="${f(y)}" rx="${f(s)}" ry="${f(ry)}" fill="#0b0e18" opacity=".38"/><path d="M ${f(x - s)} ${f(y)} A ${f(s)} ${f(ry)} 0 0 0 ${f(x + s)} ${f(y)}" fill="none" stroke="#c6cce0" stroke-opacity=".45" stroke-width="${f(1 + s * 0.04)}"/>`;
  }
  const ringBands = [[1.36, 10, '#a88a72', 0.5], [1.44, 26, '#f1dcbc', 0.85], [1.53, 18, '#ffeccc', 0.9], [1.6, 12, '#d8b48c', 0.8], [1.7, 4, '#3a2a28', 0.5], [1.78, 24, '#e9d0ae', 0.8], [1.87, 10, '#c9a27e', 0.6], [1.95, 5, '#f4e6d0', 0.45], [2.05, 3, '#e6d6bf', 0.3]];
  const rings = ringBands.map(([k, w, c, o]) => `<ellipse cx="${px}" cy="${py}" rx="${f(PR * k)}" ry="${f(PR * k * 0.22)}" fill="none" stroke="${c}" stroke-width="${w}" opacity="${o}"/>`).join('');
  const defs = `<radialGradient id="space" cx="${px}" cy="${py}" r="1700" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#1a1430"/><stop offset=".5" stop-color="#090818"/><stop offset="1" stop-color="#03030a"/></radialGradient>
  <clipPath id="disc"><circle cx="${px}" cy="${py}" r="${PR}"/></clipPath>
  <filter id="bands" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0003 0.011" numOctaves="4" seed="14" result="n"/>
    <feTurbulence type="fractalNoise" baseFrequency="0.004" numOctaves="2" seed="3" result="w"/>
    <feDisplacementMap in="n" in2="w" scale="60" xChannelSelector="R" yChannelSelector="G" result="d"/>
    <feColorMatrix in="d" type="matrix" values="2.4 0 0 0 -0.7  2.4 0 0 0 -0.7  2.4 0 0 0 -0.7  0 0 0 0 1"/>
    <feComponentTransfer><feFuncR type="table" tableValues="0.45 0.78 0.93 0.86 0.98 0.72 0.9"/><feFuncG type="table" tableValues="0.27 0.52 0.74 0.62 0.88 0.45 0.76"/><feFuncB type="table" tableValues="0.18 0.32 0.52 0.4 0.72 0.28 0.6"/></feComponentTransfer></filter>
  <radialGradient id="shade" cx="${px - PR * 0.45}" cy="${py - PR * 0.35}" r="${PR * 1.5}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#000" stop-opacity="0"/><stop offset=".45" stop-color="#000" stop-opacity=".15"/><stop offset=".75" stop-color="#05030c" stop-opacity=".8"/><stop offset="1" stop-color="#05030c" stop-opacity=".97"/></radialGradient>
  <radialGradient id="limb" cx="${px}" cy="${py}" r="${PR}" gradientUnits="userSpaceOnUse"><stop offset=".75" stop-color="#000" stop-opacity="0"/><stop offset="1" stop-color="#000" stop-opacity=".45"/></radialGradient>
  <radialGradient id="atmo" cx="${px}" cy="${py}" r="${PR + 60}" gradientUnits="userSpaceOnUse"><stop offset="${f(PR / (PR + 60) * 1000) / 1000}" stop-color="#ffcf9a" stop-opacity=".5"/><stop offset="1" stop-color="#ff9a6a" stop-opacity="0"/></radialGradient>
  <linearGradient id="atmomask" x1="${px - PR}" y1="${py - PR}" x2="${px + PR * 0.4}" y2="${py + PR * 0.2}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient>
  <mask id="lit" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect width="${W}" height="${H}" fill="url(#atmomask)"/></mask>
  <clipPath id="back"><rect x="0" y="0" width="${W}" height="${py}" transform="rotate(-11 ${px} ${py})"/></clipPath>
  <clipPath id="front"><rect x="-400" y="${py}" width="${W + 800}" height="${H}" transform="rotate(-11 ${px} ${py})"/></clipPath>
  <linearGradient id="ringshade" x1="${px - PR * 2}" y1="0" x2="${px + PR * 2}" y2="0" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff" stop-opacity="1"/><stop offset=".6" stop-color="#fff" stop-opacity=".7"/><stop offset="1" stop-color="#fff" stop-opacity=".25"/></linearGradient>
  <mask id="ringlight" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect width="${W}" height="${H}" fill="url(#ringshade)"/></mask>
  <filter id="ringblur" ${full}><feGaussianBlur stdDeviation="1.2"/></filter>
  <linearGradient id="ground" x1="0" y1="${hzc}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#6c6f86"/><stop offset=".25" stop-color="#3e4258"/><stop offset="1" stop-color="#161826"/></linearGradient>
  <filter id="regolith" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.004 0.02" numOctaves="6" seed="31" result="n"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 0  0 0 0 0 0  0 0 0 0 0  1 0 0 0 0" result="h"/>
    <feDiffuseLighting in="h" surfaceScale="9" diffuseConstant="1.1" lighting-color="#fff"><feDistantLight azimuth="200" elevation="25"/></feDiffuseLighting>
    <feComposite in2="SourceGraphic" operator="in"/></filter>
  <radialGradient id="sun"><stop offset="0" stop-color="#fff"/><stop offset=".1" stop-color="#fff6e0"/><stop offset=".35" stop-color="#ffd9a0" stop-opacity=".35"/><stop offset="1" stop-color="#ffb070" stop-opacity="0"/></radialGradient>
  <filter id="flare" x="-50%" y="-500%" width="200%" height="1100%"><feGaussianBlur stdDeviation="4"/></filter>
  ${grainDef}`;
  const body = `<rect width="${W}" height="${H}" fill="url(#space)"/>
${stars(700, 66, hzc)}
<g transform="rotate(-11 ${px} ${py})"><g clip-path="url(#back)" mask="url(#ringlight)" filter="url(#ringblur)">${rings}</g></g>
<circle cx="${px}" cy="${py}" r="${PR + 60}" fill="url(#atmo)" mask="url(#lit)"/>
<g clip-path="url(#disc)"><rect width="${W}" height="${H}" filter="url(#bands)"/>
  <ellipse cx="${px - 160}" cy="${py + 140}" rx="70" ry="34" fill="#c87a52" opacity=".85"/><ellipse cx="${px - 160}" cy="${py + 140}" rx="44" ry="18" fill="#e8a070" opacity=".8"/>
  <rect width="${W}" height="${H}" fill="url(#limb)"/><rect width="${W}" height="${H}" fill="url(#shade)"/>
</g>
<g transform="rotate(-11 ${px} ${py})"><g clip-path="url(#front)" mask="url(#ringlight)" filter="url(#ringblur)">${rings}</g></g>
<circle cx="2040" cy="300" r="34" fill="#cfd3e0"/><circle cx="2052" cy="294" r="34" fill="#0a0a16" opacity=".85"/>
<circle cx="260" cy="420" r="240" fill="url(#sun)"/><ellipse cx="260" cy="420" rx="560" ry="4" fill="#fff6dc" opacity=".5" filter="url(#flare)"/><circle cx="260" cy="420" r="14" fill="#fff"/>
<circle cx="${px}" cy="${mcy}" r="${MR}" fill="url(#ground)"/>
<circle cx="${px}" cy="${mcy}" r="${MR}" fill="#fff" filter="url(#regolith)" opacity=".35"/>
${craters}
<circle cx="${px}" cy="${mcy}" r="${MR}" fill="none" stroke="#c9cde0" stroke-width="2" opacity=".5"/>
${grain}`;
  return svg(defs, body);
}

// ---------- The deep sea ----------
function ocean() {
  const r = rng(707);
  let rays = '';
  for (let k = 0; k < 16; k++) {
    const x = 500 + r() * 1500, w = 30 + r() * 110, L = 1500, a = 0.16 + (r() - 0.5) * 0.08;
    rays += `<path d="M ${f(x)} -20 L ${f(x + w)} -20 L ${f(x + w + Math.tan(a) * L + w * 2)} ${L} L ${f(x + Math.tan(a) * L - w)} ${L} Z" opacity="${f(0.25 + r() * 0.5)}"/>`;
  }
  let snow = '';
  for (let i = 0; i < 700; i++) snow += `<circle cx="${f(r() * W)}" cy="${f(r() * H)}" r="${f(0.6 + r() * 1.8)}" opacity="${f(0.08 + r() * 0.4)}"/>`;
  let bokeh = '';
  for (let i = 0; i < 30; i++) bokeh += `<circle cx="${f(r() * W)}" cy="${f(r() * H)}" r="${f(6 + r() * 16)}" opacity="${f(0.05 + r() * 0.12)}"/>`;
  // a school of fish along an arc, each turned with it
  let fish = '';
  for (let i = 0; i < 220; i++) {
    const t = r(), a = 2.6 + t * 3.2, rad = 300 + t * 160 + (r() - 0.5) * 120;
    const x = 1760 + Math.cos(a) * rad * 1.3, y = 760 + Math.sin(a) * rad * 0.8, s = 5 + r() * 7;
    const dir = (a + Math.PI / 2) * 180 / Math.PI;
    fish += `<g transform="translate(${f(x)} ${f(y)}) rotate(${f(dir)})"><ellipse rx="${f(s * 1.6)}" ry="${f(s * 0.5)}"/><path d="M ${f(-s * 1.4)} 0 L ${f(-s * 2.4)} ${f(-s * 0.6)} L ${f(-s * 2.2)} 0 L ${f(-s * 2.4)} ${f(s * 0.6)} Z"/></g>`;
  }
  // a manta: wings, head fins, tail (our own shape)
  const half = 'M 0 -0.28 C -0.06 -0.30 -0.10 -0.34 -0.13 -0.44 C -0.17 -0.37 -0.16 -0.31 -0.19 -0.27 C -0.42 -0.25 -0.72 -0.12 -1.00 0.04 C -0.74 0.06 -0.46 0.15 -0.24 0.31 C -0.13 0.39 -0.06 0.43 0 0.45';
  const mirrorPath = half.replace(/(-?\d*\.?\d+) (-?\d*\.?\d+)/g, (m, x, y) => `${f(-parseFloat(x) * 1000) / 1000} ${y}`);
  const manta = `M ${half.slice(2)} ${mirrorPath.replace(/^M 0 -0.28 /, 'L 0 -0.28 ').split(' C ').reverse().join(' ')}`;
  const mantaShape = (() => {
    // the left outline, then the right one walked back: build both as point lists through the curves for a clean closed path
    const segs = half.slice(2).split(' C ');
    const start = segs[0].trim();
    const curves = segs.slice(1).map(c => c.trim().split(' ').map(Number));
    let d = `M ${start}`;
    curves.forEach(c => { d += ` C ${c.join(' ')}`; });
    let pts = [start.split(' ').map(Number)];
    curves.forEach(c => pts.push([c[4], c[5]]));
    // the right side: the same curves mirrored and reversed
    for (let k = curves.length - 1; k >= 0; k--) {
      const c = curves[k], p0 = pts[k];
      d += ` C ${-c[2]} ${c[3]} ${-c[0]} ${c[1]} ${-p0[0]} ${p0[1]}`;
    }
    return d + ' Z';
  })();
  void manta;
  const defs = `<linearGradient id="water" x1="0" y1="0" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#2fa6c4"/><stop offset=".18" stop-color="#137aa2"/><stop offset=".5" stop-color="#0a4471"/><stop offset=".8" stop-color="#05213f"/><stop offset="1" stop-color="#020b1e"/></linearGradient>
  <radialGradient id="sunwater" cx="1250" cy="-200" r="1300" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#c8fbff" stop-opacity=".7"/><stop offset=".4" stop-color="#6ad6e8" stop-opacity=".25"/><stop offset="1" stop-color="#6ad6e8" stop-opacity="0"/></radialGradient>
  <filter id="caustics" ${full} color-interpolation-filters="sRGB"><feTurbulence type="turbulence" baseFrequency="0.006 0.018" numOctaves="2" seed="5"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.85  0 0 0 0 1  0 0 0 0 1  -6 0 0 0 1.2"/></filter>
  ${fade('topfade', '#fff', 1, 0, 0, 420)}
  <mask id="top" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect width="${W}" height="420" fill="url(#topfade)"/></mask>
  <linearGradient id="ray" x1="0" y1="0" x2="0" y2="1400" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#e8ffff" stop-opacity=".5"/><stop offset=".6" stop-color="#a8f0ff" stop-opacity=".12"/><stop offset="1" stop-color="#a8f0ff" stop-opacity="0"/></linearGradient>
  <filter id="rays" ${full}><feGaussianBlur stdDeviation="16"/></filter>
  <filter id="soft" ${full}><feGaussianBlur stdDeviation="3"/></filter>
  <filter id="softer" ${full}><feGaussianBlur stdDeviation="1.5"/></filter>
  <linearGradient id="mantafill" x1="0" y1="-0.45" x2="0" y2="0.45" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#0d3c5c"/><stop offset="1" stop-color="#03182c"/></linearGradient>
  <linearGradient id="fishfill" x1="0" y1="300" x2="0" y2="1200" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#bfeaf5"/><stop offset="1" stop-color="#4a8ab0"/></linearGradient>
  <filter id="floor" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.01" numOctaves="3" seed="9" result="t"/>
    <feDisplacementMap in="SourceGraphic" in2="t" scale="60" xChannelSelector="R" yChannelSelector="G"/></filter>
  ${band('deep', '#06305a', 0.6, 900, 1500)}
  ${grainDef}`;
  let kelp = '';
  for (let i = 0; i < 26; i++) {
    const x0 = i < 13 ? r() * 520 : W - r() * 520, h = 300 + r() * 520, ph = r() * 6;
    let d = `M ${f(x0)} ${H + 10}`;
    for (let y = 0; y <= h; y += 30) d += ` L ${f(x0 + Math.sin(y / 90 + ph) * 26)} ${f(H + 10 - y)}`;
    kelp += `<path d="${d}" stroke-width="${f(5 + r() * 6)}"/>`;
  }
  const rocks = ridge(line(88, { scale: 260, rough: 0.6 }), 1430, 90).d;
  const body = `<rect width="${W}" height="${H}" fill="url(#water)"/>
<rect width="${W}" height="${H}" fill="url(#sunwater)"/>
<g mask="url(#top)"><rect width="${W}" height="420" filter="url(#caustics)" opacity=".5"/></g>
<g fill="url(#ray)" filter="url(#rays)">${rays}</g>
<g fill="#cdeff8" filter="url(#soft)">${bokeh}</g>
<g fill="#d6f3fb">${snow}</g>
<g fill="url(#fishfill)" opacity=".55" filter="url(#softer)">${fish}</g>
<g transform="translate(1080 600) rotate(-14) scale(400)"><path d="${mantaShape}" fill="url(#mantafill)"/><path d="M 0 0.44 C 0.02 0.7 0.05 0.9 0.1 1.15" fill="none" stroke="#04192c" stroke-width=".012"/>
  <path d="${mantaShape}" fill="none" stroke="#7fd4ec" stroke-opacity=".25" stroke-width=".006"/></g>
<rect y="900" width="${W}" height="600" fill="url(#deep)"/>
<g fill="none" stroke="#031426" stroke-linecap="round" opacity=".9">${kelp}</g>
<g filter="url(#floor)"><path d="${rocks}" fill="#020b18"/></g>
${grain}`;
  return svg(defs, body);
}

// ---------- Cherry blossoms ----------
function blossom() {
  const r = rng(808);
  let wood = '', flowers = '', petals = '';
  const flower = (x, y, s) => {
    const rot = r() * 72, c = ['#ffd3e2', '#ffc2d6', '#ffe4ee', '#ffb6cc', '#fff0f5'][Math.floor(r() * 5)];
    let p = '';
    for (let k = 0; k < 5; k++) p += `<ellipse cx="0" cy="${f(-s * 0.62)}" rx="${f(s * 0.48)}" ry="${f(s * 0.66)}" transform="rotate(${f(rot + k * 72)})"/>`;
    return `<g transform="translate(${f(x)} ${f(y)})" fill="${c}">${p}<circle r="${f(s * 0.22)}" fill="#e46a8a"/></g>`;
  };
  const branch = (x, y, ang, len, w, depth) => {
    const bend = (r() - 0.5) * 0.5;
    const x2 = x + Math.cos(ang) * len, y2 = y + Math.sin(ang) * len;
    const mx = (x + x2) / 2 + Math.cos(ang + Math.PI / 2) * len * bend * 0.3, my = (y + y2) / 2 + Math.sin(ang + Math.PI / 2) * len * bend * 0.3;
    const nx = Math.cos(ang + Math.PI / 2), ny = Math.sin(ang + Math.PI / 2), w2 = w * 0.62;
    wood += `<path d="M ${f(x + nx * w / 2)} ${f(y + ny * w / 2)} Q ${f(mx + nx * (w + w2) / 4)} ${f(my + ny * (w + w2) / 4)} ${f(x2 + nx * w2 / 2)} ${f(y2 + ny * w2 / 2)} L ${f(x2 - nx * w2 / 2)} ${f(y2 - ny * w2 / 2)} Q ${f(mx - nx * (w + w2) / 4)} ${f(my - ny * (w + w2) / 4)} ${f(x - nx * w / 2)} ${f(y - ny * w / 2)} Z"/>`;
    if (depth >= 3) {
      const n = depth >= 5 ? 9 : 4;
      for (let i = 0; i < n; i++) {
        const t = r(), px = x + (x2 - x) * t + (r() - 0.5) * 50, py = y + (y2 - y) * t + (r() - 0.5) * 50;
        flowers += flower(px, py, 9 + r() * 9);
      }
    }
    if (depth >= 6 || w < 2) return;
    const kids = depth < 2 ? 2 : 2 + (r() < 0.4 ? 1 : 0);
    for (let k = 0; k < kids; k++) branch(x2, y2, ang + (k - (kids - 1) / 2) * (0.5 + r() * 0.35) + (r() - 0.5) * 0.3 + 0.08, len * (0.68 + r() * 0.12), w2, depth + 1);
  };
  branch(-60, 40, 0.42, 420, 46, 0);
  branch(-60, 380, 0.05, 300, 30, 1);
  branch(W + 60, 140, Math.PI - 0.35, 380, 40, 0);
  for (let i = 0; i < 160; i++) {
    const x = r() * W, y = r() * H, s = 6 + r() * 8;
    petals += `<ellipse cx="${f(x)}" cy="${f(y)}" rx="${f(s * 0.5)}" ry="${f(s)}" transform="rotate(${f(r() * 180)} ${f(x)} ${f(y)})" fill="${r() < 0.5 ? '#ffc8da' : '#ffe0ea'}" opacity="${f(0.55 + r() * 0.4)}"/>`;
  }
  let bokeh = '';
  for (let i = 0; i < 16; i++) { const x = i < 8 ? r() * 700 : W - r() * 700, y = 900 + r() * 600; bokeh += `<circle cx="${f(x)}" cy="${f(y)}" r="${f(40 + r() * 90)}" opacity="${f(0.2 + r() * 0.3)}"/>`; }
  const far = ridge(line(12, { scale: 520, rough: 0.5 }), 980, 160);
  const near = ridge(line(18, { scale: 420, rough: 0.5 }), 1130, 110);
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#bcd8f2"/><stop offset=".5" stop-color="#e9e4f2"/><stop offset="1" stop-color="#fbe2ea"/></linearGradient>
  <radialGradient id="sun" cx="1500" cy="420" r="1100" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fffbef" stop-opacity=".95"/><stop offset=".3" stop-color="#fff4e6" stop-opacity=".4"/><stop offset="1" stop-color="#fff4e6" stop-opacity="0"/></radialGradient>
  <linearGradient id="far" x1="0" y1="800" x2="0" y2="1200" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#b9b2d6"/><stop offset="1" stop-color="#d8cfe6"/></linearGradient>
  <linearGradient id="near" x1="0" y1="1000" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#9a93c0"/><stop offset="1" stop-color="#c9b9d9"/></linearGradient>
  ${mist('mist0', 3, '0.0012 0.008', 2)}${band('mf0', '#fff', 0.8, 820, 1120)}
  ${mist('mist1', 7, '0.0012 0.008', 2)}${band('mf1', '#fff', 0.8, 1000, 1300)}
  <filter id="bokeh" ${full}><feGaussianBlur stdDeviation="22"/></filter>
  <filter id="petalblur" ${full}><feGaussianBlur stdDeviation="2"/></filter>
  <filter id="bark" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.02 0.2" numOctaves="2" seed="4"/>
    <feColorMatrix type="matrix" values="0 0 0 0 0.6  0 0 0 0 0.45  0 0 0 0 0.45  1.8 0 0 0 -0.9"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  <filter id="drop" ${full}><feGaussianBlur stdDeviation="2" in="SourceAlpha"/><feOffset dy="2" result="s"/><feComponentTransfer><feFuncA type="linear" slope=".25"/></feComponentTransfer><feMerge><feMergeNode/><feMergeNode in="SourceGraphic"/></feMerge></filter>
  ${grainDef}`;
  const body = `<rect width="${W}" height="${H}" fill="url(#sky)"/>
<rect width="${W}" height="${H}" fill="url(#sun)"/>
<path d="${far.d}" fill="url(#far)"/><rect y="820" width="${W}" height="300" fill="url(#mf0)" filter="url(#mist0)"/>
<path d="${near.d}" fill="url(#near)" opacity=".85"/><rect y="1000" width="${W}" height="300" fill="url(#mf1)" filter="url(#mist1)"/>
<g fill="#4a3238">${wood}</g><g fill="#fff" filter="url(#bark)" opacity=".25">${wood}</g>
<g filter="url(#drop)">${flowers}</g>
<g filter="url(#petalblur)">${petals}</g>
<g fill="#ffc4d8" filter="url(#bokeh)">${bokeh}</g>
${grain}`;
  return svg(defs, body);
}

// ---------- Peaks mirrored in a lake ----------
function lake() {
  const hz = 1010;
  // broad peaks: a ridged noise under a wide hump, so a few summits stand out; snow above an altitude that wanders
  const pk = line(44, { scale: 520, rough: 0.5, octaves: 6, step: 6 }), env = line(45, { scale: 1400, rough: 0.3, octaves: 2, step: 6 });
  const peakPts = pk.map(([x, v], i) => [x, hz - 150 - 470 * (0.45 + env[i][1] * 0.8) * Math.pow(Math.max(0, 1 - Math.abs(v) * 1.3), 1.25)]);
  const peaks = { pts: peakPts, d: `M -40 ${hz + 2} ` + peakPts.map(([x, y]) => `L ${x} ${f(y)}`).join(' ') + ` L ${W + 40} ${hz + 2} Z` };
  const alt = x => hz - 430 + 50 * Math.sin(x / 170) + 30 * Math.sin(x / 61);
  const snow = 'M ' + peakPts.map(([x, y]) => `${x} ${f(Math.min(y, alt(x)))}`).join(' L ') + ' ' + peakPts.slice().reverse().map(([x]) => `L ${x} ${f(alt(x))}`).join(' ') + ' Z';
  // the faces turned from the sun (the sun is on the left): where the ridge falls to the right, a shadow down to the foot
  let shade = '';
  for (let i = 1; i < peakPts.length; i++) { const [x0, y0] = peakPts[i - 1], [x1, y1] = peakPts[i]; if (y1 > y0) shade += `M ${x0} ${f(y0)} L ${x1} ${f(y1)} L ${x1 + 60} ${hz} L ${x0 + 60} ${hz} Z `; }
  const mid = ridge(line(52, { scale: 300, rough: 0.5 }), hz - 70, 90, hz + 2);
  const shore = ridge(line(58, { scale: 600, rough: 0.4, octaves: 3 }), hz - 8, 14, hz + 2);
  const scene = `<path d="${peaks.d}" fill="url(#rock)"/>
<path d="${peaks.d}" filter="url(#relief)" opacity=".3"/>
<path d="${snow}" fill="url(#snow)" filter="url(#snowedge)"/>
<g clip-path="url(#peakclip)"><path d="${shade}" fill="#3a3558" opacity=".35" filter="url(#shadeblur)"/></g>
<path d="${snow}" filter="url(#relief)" opacity=".35"/>
<rect y="${hz - 260}" width="${W}" height="300" fill="url(#mf)" filter="url(#mist)"/>
<path d="${mid.d}" fill="#3d4f5c"/><path d="${treeline(mid, 61, 16, 34, 80, 10)}" fill="#3d4f5c"/>
<path d="${shore.d}" fill="#1e2b30"/><path d="${treeline(shore, 67, 22, 50, 120, 6)}" fill="#1e2b30"/>`;
  const defs = `<linearGradient id="sky" x1="0" y1="0" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#3f6fae"/><stop offset=".45" stop-color="#8fb0d8"/><stop offset=".75" stop-color="#f2c6a8"/><stop offset="1" stop-color="#ffd9a6"/></linearGradient>
  <radialGradient id="glow" cx="560" cy="${hz - 120}" r="1000" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff0c8" stop-opacity=".7"/><stop offset=".4" stop-color="#ffd0a0" stop-opacity=".2"/><stop offset="1" stop-color="#ffd0a0" stop-opacity="0"/></radialGradient>
  <linearGradient id="rock" x1="0" y1="${hz - 700}" x2="0" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#8a6f86"/><stop offset=".5" stop-color="#6a5c78"/><stop offset="1" stop-color="#4a5068"/></linearGradient>
  <linearGradient id="snow" x1="0" y1="${hz - 700}" x2="${W}" y2="${hz}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#fff4ec"/><stop offset=".5" stop-color="#ffd9d0"/><stop offset="1" stop-color="#c9b8d6"/></linearGradient>
  <filter id="snowedge" ${full}><feTurbulence type="fractalNoise" baseFrequency="0.03" numOctaves="3" seed="6" result="t"/><feDisplacementMap in="SourceGraphic" in2="t" scale="14" xChannelSelector="R" yChannelSelector="G"/></filter>
  <filter id="shadeblur" ${full}><feGaussianBlur stdDeviation="3"/></filter>
  <clipPath id="peakclip"><path d="${peaks.d}"/></clipPath>
  <filter id="relief" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.012 0.004" numOctaves="5" seed="17" result="n"/>
    <feColorMatrix in="n" type="matrix" values="0 0 0 0 0.12  0 0 0 0 0.1  0 0 0 0 0.2  3 0 0 0 -1.45" result="a"/><feComposite in="a" in2="SourceGraphic" operator="in"/></filter>
  ${mist('mist', 9, '0.0012 0.008', 2.2)}${band('mf', '#fff1ea', 0.7, hz - 260, hz + 40)}
  <linearGradient id="water" x1="0" y1="${hz}" x2="0" y2="${H}" gradientUnits="userSpaceOnUse"><stop offset="0" stop-color="#7a8cae"/><stop offset="1" stop-color="#1e2a44"/></linearGradient>
  ${wetDef('ripple', 5, '1.5 4', 16)}
  ${fade('reflfade', '#fff', 0.8, 0.25, hz, H)}
  <mask id="reflmask" maskUnits="userSpaceOnUse" x="0" y="0" width="${W}" height="${H}"><rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#reflfade)"/></mask>
  <filter id="sheen" ${full} color-interpolation-filters="sRGB"><feTurbulence type="fractalNoise" baseFrequency="0.0012 0.06" numOctaves="2" seed="8"/>
    <feColorMatrix type="matrix" values="0 0 0 0 1  0 0 0 0 0.95  0 0 0 0 0.9  4 0 0 0 -2.5"/><feComposite in2="SourceGraphic" operator="in"/></filter>
  ${grainDef}`;
  const r = rng(9);
  let birds = '';
  for (let i = 0; i < 5; i++) { const x = 1500 + r() * 300, y = 300 + r() * 120, k = 6 + r() * 5; birds += `<path d="M ${f(x - k)} ${f(y - k * 0.3)} Q ${f(x - k * 0.45)} ${f(y - k * 0.55)} ${f(x)} ${f(y)} Q ${f(x + k * 0.45)} ${f(y - k * 0.55)} ${f(x + k)} ${f(y - k * 0.3)}"/>`; }
  const body = `<rect width="${W}" height="${hz}" fill="url(#sky)"/><rect width="${W}" height="${hz}" fill="url(#glow)"/>
<g fill="none" stroke="#3a3a58" stroke-width="2.2" opacity=".6">${birds}</g>
${scene}
<rect y="${hz}" width="${W}" height="${H - hz}" fill="url(#water)"/>
<g mask="url(#reflmask)"><g filter="url(#ripple)" transform="translate(0 ${2 * hz}) scale(1 -1)"><rect width="${W}" height="${hz}" fill="url(#sky)"/><rect width="${W}" height="${hz}" fill="url(#glow)"/>${scene}</g></g>
<rect y="${hz}" width="${W}" height="${H - hz}" filter="url(#sheen)" opacity=".3"/>
<rect y="${hz - 1}" width="${W}" height="2" fill="#fff" opacity=".25"/>
${grain}`;
  return svg(defs, body);
}

const scenes = { neon, synthwave, alley, roadster, trails, retro, glass, mesh, chrome, lowpoly, blocks, planet, ocean, blossom, lake };
module.exports = { names: Object.keys(scenes) };
if (require.main === module) {
  for (const [name, make] of Object.entries(scenes)) {
    if (process.argv[3] && !process.argv.slice(3).includes(name)) continue;
    fs.writeFileSync(path.join(OUT, name + '.svg'), make());
    console.log(name, Math.round(fs.statSync(path.join(OUT, name + '.svg')).size / 1024), 'KB');
  }
}
