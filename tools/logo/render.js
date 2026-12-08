// Rastert SVG-Dateien mit Chromium in PNG (transparenter Hintergrund). Aufruf durch logo.py.
const { chromium } = require('playwright');
const fs = require('fs');
(async () => {
  const jobs = JSON.parse(process.argv[2]);
  const browser = await chromium.launch();
  const page = await browser.newPage({ deviceScaleFactor: 1 });
  await page.emulateMedia({ colorScheme: 'light' });
  for (const j of jobs) {
    const data = 'data:image/svg+xml;base64,' + fs.readFileSync(j.src).toString('base64');
    await page.setViewportSize({ width: j.size, height: j.size });
    await page.setContent(`<html><body style="margin:0;background:transparent"><img src="${data}" width="${j.size}" height="${j.size}" style="display:block"></body></html>`);
    await page.waitForFunction(() => document.images[0].complete);
    await page.screenshot({ path: j.out, omitBackground: true, clip: { x: 0, y: 0, width: j.size, height: j.size } });
  }
  await browser.close();
})().catch(e => { console.error(e); process.exit(1); });
