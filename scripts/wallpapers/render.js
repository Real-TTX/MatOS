// The wallpapers of the home screen, each as a JPEG for the screen and a small one for the picker. A picture with a shader (shaders/<name>.frag, shade.js) is computed per
// pixel on the graphics card: light, volume, terrain; a shader wins over an SVG of the same name. The others are drawn as SVG (views.js, scenes.js, more.js).
// Nothing is downloaded; every picture is drawn here. Run it again after changing a generator:
//   cd tests/e2e && npm install && cd ../.. && node scripts/wallpapers/render.js [names...]
// With names, only those pictures are rendered (the others stay as they are).
// It uses Playwright's own headless shell (like the browser checks). The JPEGs land in src/MatOS.Web/wwwroot/img/wallpapers.
const { execFileSync } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { launch } = require('./browser.js');
const { draw, has, ARGS, alone } = require('./shade.js');

const OUT = path.join(__dirname, '..', '..', 'src', 'MatOS.Web', 'wwwroot', 'img', 'wallpapers');
const ALL = ['orbit-dark', 'orbit-light', 'silk-light', 'silk-dark', 'earth', 'jungle', 'lagoon', 'mountains', ...require('./scenes.js').names, ...require('./more.js').names];
const NAMES = process.argv.length > 2 ? ALL.filter(n => process.argv.slice(2).includes(n)) : ALL;
const SIZES = [['', 2560, 1600, 84, 2], ['-thumb', 480, 300, 80, 3]];

(async () => {
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mv-wallpapers-'));
  execFileSync(process.execPath, [path.join(__dirname, 'views.js'), tmp], { stdio: 'inherit' });
  execFileSync(process.execPath, [path.join(__dirname, 'scenes.js'), tmp], { stdio: 'inherit' });
  execFileSync(process.execPath, [path.join(__dirname, 'more.js'), tmp], { stdio: 'inherit' });
  fs.mkdirSync(OUT, { recursive: true });

  const browser = await launch(ARGS);
  for (const name of NAMES) {
    if (has(name)) {
      await alone(async () => {
        const page = await browser.newPage();
        for (const [suffix, w, h, quality, aa] of SIZES) {
          const file = path.join(OUT, `${name}${suffix}.jpg`);
          fs.writeFileSync(file, await draw(page, name, { w, h, aa, quality: quality / 100 }));
          console.log(path.basename(file), Math.round(fs.statSync(file).size / 1024) + ' KB');
        }
        await page.close();
      });
      continue;
    }

    const svg = fs.readFileSync(path.join(tmp, name + '.svg'), 'utf8');
    for (const [suffix, w, h, quality] of SIZES) {
      const page = await browser.newPage({ viewport: { width: w, height: h } });
      // The SVG inline at the size of the picture, so its noise filters are computed at that size.
      await page.setContent(`<html><body style="margin:0;overflow:hidden">${svg.replace('<svg ', `<svg width="${w}" height="${h}" `)}</body></html>`);
      await page.waitForTimeout(500);
      const file = path.join(OUT, `${name}${suffix}.jpg`);
      await page.screenshot({ path: file, type: 'jpeg', quality });
      console.log(path.basename(file), Math.round(fs.statSync(file).size / 1024) + ' KB');
      await page.close();
    }
  }
  await browser.close();
  fs.rmSync(tmp, { recursive: true, force: true });
})().catch(e => { console.error(e); process.exit(1); });

