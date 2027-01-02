// Draws the images of the Setup program into ../../installer: app.ico, side-*.png (the welcome and finish pages) and
// small-*.png (the corner of the other pages), one per size Inno Setup 6.7 shows at 100 to 250 % scaling.
// Run from docs/media: npm ci && node setup-images.mjs (needs Chrome).
// The logo is the one in the header of src/BluettiWatcher/Web/station.html; no words, every language shares the images.
import { readdirSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { chromium } from 'playwright-core';

const OUT = join(import.meta.dirname, '..', '..', 'installer');
const TILE = '#26282c', OK = '#5fad65', TOP = '#1f2126', BOTTOM = '#131417', LINE = '#3a3d43';
const SIDE = [[202, 386], [269, 515], [336, 643], [403, 772], [430, 824], [498, 953], [534, 1022]];
const SMALL = [58, 77, 97, 116, 124, 143, 159];

// The header's logo on its own 34-unit grid, shown without the 1-unit margin.
const LOGO = `<rect x="1" y="1" width="32" height="32" rx="9" fill="${TILE}"/>` +
  `<rect x="8" y="11" width="16" height="12" rx="2.5" fill="none" stroke="${OK}" stroke-width="2"/>` +
  `<rect x="24.5" y="14.5" width="2.5" height="5" rx="1" fill="${OK}"/>` +
  `<path d="M17 13.5l-3.5 4.5h3l-1 3.5 3.5-4.5h-3z" fill="${OK}"/>`;
const svg = (w, h, box, body) => `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="${box}">${body}</svg>`;
const logo = (size, margin = 0) => svg(size, size, `${1 - margin} ${1 - margin} ${32 + 2 * margin} ${32 + 2 * margin}`, LOGO);

// Up to 24 px the header's lines are thinner than a pixel: the same picture on whole pixels, its battery larger.
function smallIcon(size) {
  const u = size / 16, r = Math.round;
  const x = r(1.6 * u), w = r(11.2 * u), y = r(3.8 * u), h = size - 2 * y, line = Math.max(1, r(u));
  const cx = x + w / 2, cy = size / 2, b = (h / 2 - line) * 0.92;
  return svg(size, size, `0 0 ${size} ${size}`, `<rect width="${size}" height="${size}" rx="${3.6 * u}" fill="${TILE}"/>` +
    `<rect x="${x + line / 2}" y="${y + line / 2}" width="${w - line}" height="${h - line}" rx="${1.3 * u}" fill="none" stroke="${OK}" stroke-width="${line}"/>` +
    `<rect x="${x + w}" y="${cy - r(1.4 * u)}" width="${Math.max(1, r(1.3 * u))}" height="${2 * r(1.4 * u)}" fill="${OK}"/>` +
    `<path d="M${cx + b * 0.45} ${cy - b} L${cx - b * 0.95} ${cy + b * 0.2} H${cx - b * 0.05} L${cx - b * 0.45} ${cy + b} L${cx + b * 0.95} ${cy - b * 0.2} H${cx + b * 0.05} Z" fill="${OK}"/>`);
}

const side = (w, h) => svg(w, h, '0 0 202 386', `<defs>` +
  `<linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${TOP}"/><stop offset="1" stop-color="${BOTTOM}"/></linearGradient>` +
  `<radialGradient id="l"><stop offset="0" stop-color="${OK}" stop-opacity=".16"/><stop offset="1" stop-color="${OK}" stop-opacity="0"/></radialGradient></defs>` +
  `<rect width="202" height="386" fill="url(#g)"/><circle cx="101" cy="193" r="130" fill="url(#l)"/>` +
  `<svg x="53" y="145" width="96" height="96" viewBox="1 1 32 32">${LOGO}<rect x="1.15" y="1.15" width="31.7" height="31.7" rx="8.85" fill="none" stroke="${LINE}" stroke-width=".3"/></svg>`);

// BITMAPINFOHEADER, the rows bottom up as BGRA, then an empty 1-bit mask: the alpha channel decides.
function bitmap(size, rgba) {
  const header = Buffer.alloc(40), pixels = Buffer.alloc(size * size * 4);
  header.writeUInt32LE(40, 0);
  header.writeInt32LE(size, 4);
  header.writeInt32LE(size * 2, 8);
  header.writeUInt16LE(1, 12);
  header.writeUInt16LE(32, 14);
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const from = (y * size + x) * 4, to = ((size - 1 - y) * size + x) * 4;
    pixels[to] = rgba[from + 2]; pixels[to + 1] = rgba[from + 1]; pixels[to + 2] = rgba[from]; pixels[to + 3] = rgba[from + 3];
  }
  return Buffer.concat([header, pixels, Buffer.alloc(Math.ceil(size / 32) * 4 * size)]);
}
// An .ico of 32-bit bitmaps, which every reader of icons takes; the 256 px one is a PNG.
function ico(images) {
  const head = Buffer.alloc(6 + 16 * images.length);
  head.writeUInt16LE(1, 2);
  head.writeUInt16LE(images.length, 4);
  let offset = head.length;
  const bodies = images.map(({ size, png, rgba }, i) => {
    const body = size === 256 ? png : bitmap(size, rgba), at = 6 + 16 * i;
    head[at] = head[at + 1] = size % 256;
    head.writeUInt16LE(1, at + 4);
    head.writeUInt16LE(32, at + 6);
    head.writeUInt32LE(body.length, at + 8);
    head.writeUInt32LE(offset, at + 12);
    offset += body.length;
    return body;
  });
  return Buffer.concat([head, ...bodies]);
}

const browser = await chromium.launch({ channel: 'chrome' });
try {
  const page = await browser.newPage();
  const draw = async (source, w, h) => {
    const { png, rgba } = await page.evaluate(async ([source, w, h]) => {
      const img = new Image();
      img.src = `data:image/svg+xml;base64,${btoa(source)}`;
      await img.decode();
      const c = document.createElement('canvas');
      c.width = w; c.height = h;
      const g = c.getContext('2d');
      g.drawImage(img, 0, 0, w, h);
      return { png: c.toDataURL('image/png').split(',')[1], rgba: [...g.getImageData(0, 0, w, h).data] };
    }, [source, w, h]);
    return { size: w, png: Buffer.from(png, 'base64'), rgba };
  };
  for (const old of readdirSync(OUT)) if (/^(side|small)-\d+\.png$/.test(old)) rmSync(join(OUT, old));
  for (const [w, h] of SIDE) writeFileSync(join(OUT, `side-${w}.png`), (await draw(side(w, h), w, h)).png);
  // Setup puts it into the very corner of the window: the margin is part of the picture.
  for (const s of SMALL) writeFileSync(join(OUT, `small-${s}.png`), (await draw(logo(s, 8), s, s)).png);
  const icons = [];
  for (const s of [16, 20, 24, 32, 40, 48, 64, 256]) icons.push(await draw(s <= 24 ? smallIcon(s) : logo(s), s, s));
  writeFileSync(join(OUT, 'app.ico'), ico(icons));
} finally {
  await browser.close();
}
console.log(`setup-images.mjs: wrote app.ico, ${SIDE.length} side and ${SMALL.length} small images to installer/`);
