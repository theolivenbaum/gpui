// Regenerates the Chromium references for ChromiumParityTests: every <name>.html here is screenshot by Chromium
// (Playwright) into <name>.png at the size and device scale its first line declares (<!-- size: WxH scale: S -->).
//   node tests/Gpui.Tests/Chromium/capture.mjs            all cases
//   node tests/Gpui.Tests/Chromium/capture.mjs bg-repeat  one case
// Needs Playwright with Chromium (npm i -g playwright; npx playwright install chromium).
import { createRequire } from 'node:module';
import { readFileSync, readdirSync } from 'node:fs';
import { dirname, join, basename } from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');
const here = dirname(fileURLToPath(import.meta.url));
const only = process.argv.slice(2);
const cases = readdirSync(here).filter(f => f.endsWith('.html')).map(f => basename(f, '.html')).filter(n => only.length === 0 || only.includes(n));
const browser = await chromium.launch();
for (const name of cases) {
  const html = readFileSync(join(here, `${name}.html`), 'utf8');
  const m = /size:\s*(\d+)x(\d+)(?:\s+scale:\s*([\d.]+))?/.exec(html);
  if (!m) throw new Error(`${name}.html: no size line`);
  const page = await browser.newPage({ viewport: { width: +m[1], height: +m[2] }, deviceScaleFactor: +(m[3] ?? 1) });
  await page.setContent(html, { waitUntil: 'load' });
  await page.evaluate(() => document.fonts.ready);
  await page.waitForTimeout(50);
  await page.screenshot({ path: join(here, `${name}.png`) });
  await page.close();
  console.log(`wrote ${name}.png`);
}
await browser.close();
