// Draws ../social-preview.png, the image GitHub shows when the repository is linked: 1280 x 640, the real dashboard on
// demo data beside the pitch. Run from docs/media: npm ci && node social.mjs (needs Chrome).
// Uploaded by hand: repository Settings, General, Social preview.
import { join } from 'node:path';
import { chromium } from 'playwright-core';
import { ORIGIN, START, CUT_AT, serve } from './demo-data.mjs';

const MINUTE = CUT_AT + 180; // three hours into the cut
const browser = await chromium.launch({ channel: 'chrome' });
// One part of the page at `width`, as a data URI: `box` returns its rectangle in the page.
async function part(width, box) {
  const ctx = await browser.newContext({ viewport: { width, height: 2400 }, deviceScaleFactor: 2, colorScheme: 'dark', locale: 'en-US', reducedMotion: 'reduce' });
  await serve(ctx, () => MINUTE);
  const page = await ctx.newPage();
  await page.clock.setFixedTime(START + MINUTE * 60000);
  await page.goto(`${ORIGIN}/`);
  await page.waitForTimeout(2000);
  const png = await page.screenshot({ clip: await page.evaluate(box) });
  await ctx.close();
  return `data:image/png;base64,${png.toString('base64')}`;
}
try {
  // the ring and the first column of tiles (Load now, Reaches) are one rectangle
  const ring = await part(1280, () => {
    const card = (id) => document.getElementById(id).closest('.card, .tile').getBoundingClientRect();
    const a = card('pct'), b = card('load');
    return { x: a.left, y: a.top, width: b.right - a.left, height: a.height };
  });
  const chart = await part(660, () => {
    const c = document.getElementById('chart').closest('.card').getBoundingClientRect();
    return { x: c.left, y: c.top, width: c.width, height: document.getElementById('chart').getBoundingClientRect().bottom - c.top };
  });
  const page = await browser.newPage({ viewport: { width: 1280, height: 640 }, deviceScaleFactor: 1 });
  await page.setContent(`<style>
    * { box-sizing: border-box }
    body { margin: 0; width: 1280px; height: 640px; padding: 40px; display: flex; gap: 44px; align-items: center; background: #111214; color: #e4e6ea; font-family: system-ui, "Segoe UI", sans-serif }
    .l { width: 600px; display: flex; flex-direction: column; gap: 24px }
    h1 { margin: 0; font-size: 66px; line-height: 1; letter-spacing: -1px }
    h1 b { color: #5fad65 }
    p { margin: 0; font-size: 28px; line-height: 1.32; font-weight: 600 }
    .uk { font-size: 22px; font-weight: 400; color: #7cc982 }
    .s { display: flex; flex-wrap: wrap; gap: 10px }
    .s span { padding: 8px 14px; border: 1px solid #2c2e33; border-radius: 20px; background: #1a1b1e; font-size: 17px }
    .r { width: 556px; display: flex; flex-direction: column; gap: 12px }
    img { display: block; width: 100%; border-radius: 12px }
  </style>
  <div class="l">
    <h1>Bluetti Watcher<b>.</b></h1>
    <p>Keeps your Windows PC running through power cuts on a BLUETTI station, and hibernates it before the battery is empty.</p>
    <p class="uk">Комп'ютер працює під час відключень світла</p>
    <div class="s"><span style="color:#5fad65">mains lost: eco</span><span style="color:#e0a53a">20% emergency</span><span style="color:#db5c5c">10% stop</span><span style="color:#548af7">5% hibernate</span></div>
    <div class="s"><span>Planned outages</span><span>Bluetooth or cloud</span><span>Read only</span></div>
  </div>
  <div class="r"><img src="${ring}"><img src="${chart}"></div>`);
  await page.screenshot({ path: join(import.meta.dirname, '..', 'social-preview.png') });
} finally {
  await browser.close();
}
console.log('social.mjs: wrote docs/social-preview.png');
