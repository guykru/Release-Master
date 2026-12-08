// Erzeugt die Bilder für das README aus der laufenden Anwendung.
const { chromium } = require('playwright');
(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
  await page.goto('http://127.0.0.1:5080');
  await page.waitForSelector('#rels tr');
  await page.screenshot({ path: 'docs/screenshots/uebersicht.png', fullPage: true });
  await page.click('#rels tr button');
  await page.waitForSelector('.entry');
  await page.locator('#detail').screenshot({ path: 'docs/screenshots/release.png' });
  await browser.close();
})().catch((e) => { console.error(e); process.exit(1); });
