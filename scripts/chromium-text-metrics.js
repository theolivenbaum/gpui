// Regenerates tests/Gpui.Tests/Data/Chromium/baselines.json: where Chromium puts the baselines of three lines of text for
// several fonts, sizes and line heights, the ground truth for GPUI's port-only `BaselineMetrics.Css` (`CssBaselineTests`),
// and tests/Gpui.Tests/Data/Chromium/variable-widths.json: the widths of text in variable fonts with optical sizing on and
// off and explicit `font-variation-settings`, for `FontVariations` and `FontOpticalSizing` (`FontVariationTests`).
//
//   NODE_PATH=$(npm root -g) node scripts/chromium-text-metrics.js
//
// A zero-size inline-block aligned to the baseline marks it, one line at a time (it would stretch a line box whose line
// height leaves its descent negative); offsets are from the top of the block, in CSS px.
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const root = path.join(__dirname, '..');
const fonts = [
  { family: 'IBM Plex Sans', file: 'tests/Gpui.Tests/Fonts/IBMPlexSans-Regular.ttf' },
  { family: 'Literata', file: 'tests/Gpui.Tests/Fonts/Literata-VF.ascii.ttf' },
  { family: 'Inter', file: '.references/samples/cellar/apps/desktop-gpui/assets/fonts/inter/inter-latin-wght-normal.woff2' },
  { family: 'Noto Sans CJK SC', file: 'tests/Gpui.Tests/Fonts/NotoSansCJKsc.subset.otf' },
  { family: 'Zeitung Serif', file: 'tests/Gpui.Tests/Fonts/ZeitungSerif-opsz.ascii.ttf' },
];
const sizes = [9, 10, 11, 12, 13, 14, 14.56, 15, 16, 17, 18, 20, 22, 24, 28, 32];
const lineHeights = ['1', '1.15', '1.2', '1.25', '1.4', '1.5', '1.618', '2', '20px', '17.5px'];

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage();
  const faces = fonts.map(f => `@font-face { font-family: '${f.family}'; src: url('file://${path.join(root, f.file)}'); }`).join('\n');
  const html = path.join(require('os').tmpdir(), 'gpui-text-metrics.html');
  fs.writeFileSync(html, `<!doctype html><html><head><style>${faces}
    body { margin: 0; } .m { display: inline-block; width: 0; height: 0; vertical-align: baseline; }
    div.t { position: absolute; left: 0; top: 0; width: 2000px; white-space: nowrap; }</style></head><body></body></html>`);
  await page.goto('file://' + html);
  await page.evaluate(async (families) => { for (const f of families) await document.fonts.load(`16px '${f}'`); }, fonts.map(f => f.family));
  const cases = [];
  for (const f of fonts) for (const size of sizes) for (const lh of lineHeights) cases.push({ family: f.family, size, lineHeight: lh });
  const results = await page.evaluate((cases) => cases.map(c => {
    const block = (html) => {
      const d = document.createElement('div');
      d.className = 't';
      d.style.fontFamily = `'${c.family}'`;
      d.style.fontSize = c.size + 'px';
      d.style.lineHeight = c.lineHeight;
      d.innerHTML = html;
      document.body.appendChild(d);
      return d;
    };
    const lines = ['Hxg', 'Hxg', 'Hxg'];
    const baselines = lines.map((_, k) => {
      const d = block(lines.map((l, i) => i === k ? l + '<span class="m"></span>' : l).join('<br>'));
      const y = d.querySelector('.m').getBoundingClientRect().top - d.getBoundingClientRect().top;
      d.remove();
      return y;
    });
    const d = block(lines.join('<br>'));
    const height = d.getBoundingClientRect().height;
    d.remove();
    return { ...c, baselines, height };
  }), cases);
  const out = path.join(root, 'tests', 'Gpui.Tests', 'Data', 'Chromium', 'baselines.json');
  fs.writeFileSync(out, JSON.stringify({ chromium: browser.version(), cases: results }, null, 0).replace(/\},\{/g, '},\n{') + '\n');
  // Variable fonts: the width of a line of text.
  const variable = [];
  const texts = ['Hamburgefonstiv', 'The quick brown fox jumps over the lazy dog 0123456789'];
  const settings = [
    { opticalSizing: 'none', variations: 'normal' },
    { opticalSizing: 'auto', variations: 'normal' },
    { opticalSizing: 'auto', variations: '"opsz" 40' },
    { opticalSizing: 'none', variations: '"opsz" 9' },
  ];
  for (const size of [8, 9, 10, 11, 12, 13, 14, 14.56, 16, 18, 20, 24, 32, 40, 48, 60, 72]) {
    for (const s of settings) for (const text of texts) variable.push({ family: 'Zeitung Serif', size, weight: 400, ...s, text });
  }
  for (const size of [12, 16, 24]) {
    for (const [weight, variations] of [[400, 'normal'], [650, 'normal'], [400, '"wght" 650'], [900, '"wght" 300']]) {
      for (const text of texts) variable.push({ family: 'Literata', size, weight, opticalSizing: 'auto', variations, text });
    }
  }
  const widths = await page.evaluate((cases) => cases.map(c => {
    const span = document.createElement('span');
    span.style.cssText = `position:absolute;white-space:pre;font-family:'${c.family}';font-size:${c.size}px;font-weight:${c.weight};` +
      `font-optical-sizing:${c.opticalSizing};font-variation-settings:${c.variations};font-kerning:normal`;
    span.textContent = c.text;
    document.body.appendChild(span);
    const width = span.getBoundingClientRect().width;
    span.remove();
    return { ...c, width };
  }), variable);
  fs.writeFileSync(path.join(root, 'tests', 'Gpui.Tests', 'Data', 'Chromium', 'variable-widths.json'),
    JSON.stringify({ chromium: browser.version(), cases: widths }, null, 0).replace(/\},\{/g, '},\n{') + '\n');
  console.log('Chromium', browser.version(), results.length, 'baseline cases,', widths.length, 'variable font widths');
  await browser.close();
})();
