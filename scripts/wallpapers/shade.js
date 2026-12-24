// Renders a wallpaper from a fragment shader (scripts/wallpapers/shaders/<name>.frag, GLSL ES 3.00): light, volume and terrain are computed per pixel,
// which flat SVG shapes cannot do. Nothing is downloaded. The picture is drawn in small tiles (so no GPU time limit is hit) with several samples per pixel,
// added up in floating point, then tone-mapped by the shader itself, dithered here (no banding in a sky) and written as JPEG.
//   node scripts/wallpapers/shade.js <name> [--w 2560] [--h 1600] [--aa 3] [--out file.jpg] [--define KEY=VALUE]
// A shader has: #include "common.glsl" (noise, rotation, tone mapping; optional) and  vec3 render(vec2 frag)  -> the colour, 0..1, sRGB.
//   uniforms: uRes (the size of the picture in pixels), uSeed (a float per sample, for soft shadows and blur); frag.y runs upwards.
const fs = require('fs');
const path = require('path');

const DIR = path.join(__dirname, 'shaders');

function source(name, defines) {
  const read = f => fs.readFileSync(path.join(DIR, f), 'utf8').replace(/^\s*#include\s+"([^"]+)"\s*$/gm, (_, inc) => read(inc));
  return `#version 300 es
precision highp float; precision highp int; precision highp sampler2D;
uniform vec2 uRes; uniform vec2 uTile; uniform vec2 uJitter; uniform float uSeed;
out vec4 outColor;
${Object.entries(defines).map(([k, v]) => `#define ${k} ${v}`).join('\n')}
${read(name + '.frag')}
void main() { vec3 c = render(gl_FragCoord.xy + uTile + uJitter - .5); if (any(isnan(c)) || any(isinf(c))) c = vec3(0.); outColor = vec4(clamp(c, 0., 1.), 1.); }`;
}

/** Draws one shader on an open page of the browser and returns the JPEG as a buffer. */
async function draw(page, name, { w, h, aa = 3, quality = 0.9, tile = 160, defines = {} }) {
  const url = await page.evaluate(async ({ frag, w, h, aa, quality, tile }) => {
    const canvas = document.createElement('canvas');
    canvas.width = tile; canvas.height = tile;
    const gl = canvas.getContext('webgl2', { antialias: false, preserveDrawingBuffer: true });
    if (!gl) { throw new Error('no WebGL2'); }
    if (!gl.getExtension('EXT_color_buffer_float')) { throw new Error('no float targets'); }
    const compile = (type, src) => {
      const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) { throw new Error(gl.getShaderInfoLog(s)); }
      return s;
    };
    const prog = gl.createProgram();
    gl.attachShader(prog, compile(gl.VERTEX_SHADER, '#version 300 es\nvoid main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.-1.,0.,1.);}'));
    gl.attachShader(prog, compile(gl.FRAGMENT_SHADER, frag));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) { throw new Error(gl.getProgramInfoLog(prog)); }
    const tex = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, tex); gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA32F, tile, tile);
    const fb = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, fb); gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
    gl.useProgram(prog); gl.viewport(0, 0, tile, tile);
    const at = n => gl.getUniformLocation(prog, n);
    gl.uniform2f(at('uRes'), w, h);
    const uTile = at('uTile'), uJitter = at('uJitter'), uSeed = at('uSeed');
    const sum = new Float32Array(w * h * 3), buf = new Float32Array(tile * tile * 4);
    for (let y = 0; y < h; y += tile) {
      for (let x = 0; x < w; x += tile) {
        gl.uniform2f(uTile, x, y);
        for (let s = 0; s < aa * aa; s++) {
          gl.uniform2f(uJitter, (s % aa + .5) / aa, (Math.floor(s / aa) + .5) / aa);
          gl.uniform1f(uSeed, s + 1);
          gl.drawArrays(gl.TRIANGLES, 0, 3);
          gl.readPixels(0, 0, tile, tile, gl.RGBA, gl.FLOAT, buf);
          for (let j = 0; j < tile && y + j < h; j++) {
            for (let i = 0; i < tile && x + i < w; i++) {
              const o = ((h - 1 - y - j) * w + x + i) * 3, p = (j * tile + i) * 4;
              sum[o] += buf[p]; sum[o + 1] += buf[p + 1]; sum[o + 2] += buf[p + 2];
            }
          }
        }
        await new Promise(r => setTimeout(r, 0));
      }
    }
    const out = document.createElement('canvas'); out.width = w; out.height = h;
    const ctx = out.getContext('2d'), img = ctx.createImageData(w, h), n = aa * aa;
    let seed = 1;
    const rnd = () => { seed = (seed * 16807) % 2147483647; return seed / 2147483647; };
    for (let i = 0; i < w * h; i++) {
      for (let c = 0; c < 3; c++) { img.data[i * 4 + c] = sum[i * 3 + c] / n * 255 + rnd() + rnd() - .5; }   // a triangle of noise, one step wide: no banding
      img.data[i * 4 + 3] = 255;
    }
    ctx.putImageData(img, 0, 0);
    return out.toDataURL('image/jpeg', quality);
  }, { frag: source(name, defines), w, h, aa, quality, tile });
  return Buffer.from(url.slice(url.indexOf(',') + 1), 'base64');
}

/** What the browser needs so that a shader runs on the GPU (Windows: Direct3D through ANGLE; elsewhere what is there). */
const ARGS = process.platform === 'win32' ? ['--use-angle=d3d11', '--enable-gpu', '--ignore-gpu-blocklist'] : ['--ignore-gpu-blocklist'];

/** One render at a time on this machine: a lock beside the temporary files, given up after ten minutes. */
async function alone(work) {
  const lock = path.join(require('os').tmpdir(), 'matos-wallpapers.lock');
  for (;;) {
    try { fs.mkdirSync(lock); break; } catch {
      try { if (Date.now() - fs.statSync(lock).mtimeMs > 600000) { fs.rmdirSync(lock); } } catch { /* gone meanwhile */ }
      await new Promise(r => setTimeout(r, 250 + Math.random() * 250));
    }
  }
  try { return await work(); } finally { fs.rmSync(lock, { recursive: true, force: true }); }
}

const has = name => fs.existsSync(path.join(DIR, name + '.frag'));

module.exports = { draw, has, ARGS, alone };

if (require.main === module) {
  const args = process.argv.slice(2), opt = (k, d) => { const i = args.indexOf('--' + k); return i < 0 ? d : args[i + 1]; };
  const name = args[0], w = +opt('w', 1280), h = +opt('h', 800), aa = +opt('aa', 1), out = opt('out', name + '.jpg');
  const defines = Object.fromEntries(args.flatMap((a, i) => a === '--define' ? [args[i + 1].split('=')] : []));
  (async () => {
    const { launch } = require('./browser.js');
    await alone(async () => {
      const browser = await launch(ARGS);
      try {
        const page = await browser.newPage();
        const at = Date.now();
        fs.writeFileSync(out, await draw(page, name, { w, h, aa, defines }));
        console.log(`${out} ${w}x${h} aa${aa} ${Math.round(fs.statSync(out).size / 1024)} KB in ${((Date.now() - at) / 1000).toFixed(1)} s`);
      } finally { await browser.close(); }
    });
  })().catch(e => { console.error(String(e.message || e).slice(0, 3000)); process.exit(1); });
}
