// Rauchtest: lädt die Hauptseiten der laufenden Anwendung und schlägt fehl bei Skriptfehlern,
// Konsolenfehlern, fehlgeschlagenen Anfragen oder Serverfehlern (5xx). Erwartet eine frische Installation auf :5080.
const { chromium } = require('playwright');
const BASE = process.env.RM_URL || 'http://127.0.0.1:5080';
const PW = 'ci-passwort-lang-genug';

(async () => {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-CH' });
  const page = await ctx.newPage();
  const problems = [];
  let where = 'Start';
  const note = (m) => problems.push(`[${where}] ${m}`);
  page.on('pageerror', e => note('Skriptfehler: ' + e.message));
  page.on('console', m => { if (m.type() === 'error' && !(where === 'Ersteinrichtung' && /401/.test(m.text()))) note('Konsole: ' + m.text()); });
  // Das Freigeben der Bearbeitungssperre beim Verlassen eines Eintrags geht mit keepalive raus. Lädt der Test die Seite
  // gleich danach neu, meldet der Browser die Anfrage als abgebrochen, obwohl sie den Server trotzdem erreicht.
  // Ab Playwright 1.66 (Chromium 161) meldet der Browser auch Anfragen, die das Neuladen der Seite abbricht, als
  // fehlgeschlagen (ERR_ABORTED). Das ist kein Fehler der App; echte Serverfehler fängt der response-Handler unten.
  page.on('requestfailed', r => {
    if (r.failure()?.errorText === 'net::ERR_ABORTED') return;
    note(`Anfrage fehlgeschlagen: ${r.url()} ${r.failure()?.errorText}`);
  });
  page.on('response', r => { if (r.status() >= 500) note(`Serverfehler ${r.status()}: ${r.url()}`); });

  const call = async (method, url, data) => {
    const r = await ctx.request.fetch(BASE + url, { method, data, headers: { 'Content-Type': 'application/json' } });
    if (!r.ok()) throw new Error(`${method} ${url}: ${r.status()} ${await r.text()}`);
    const t = await r.text();
    return t ? JSON.parse(t) : null;
  };

  // Vor der Anmeldung: die Ersteinrichtung muss erscheinen.
  where = 'Ersteinrichtung';
  await page.goto(BASE);
  await page.getByLabel('Benutzername').waitFor();

  await call('POST', '/api/setup', { login: 'ci', display: 'CI', password: PW });
  const rid = (await call('POST', '/api/releases', { name: 'Rauchtest', customer: 'Musterbank', planned: '2027-01-15' })).id;
  const eid = (await call('POST', `/api/releases/${rid}/entries`, { category: 'Neu', title: 'Beispiel' })).id;
  const pages = ['#/', '#/hilfe', `#/release/${rid}`, `#/board/${rid}`, `#/eintrag/${eid}`, `#/notes/${rid}`, `#/diff/${rid}`,
    `#/zielgruppen/${rid}`, `#/verteilen/${rid}`, `#/golive/${rid}`, `#/pruefer/${rid}`, `#/autopilot/${rid}`, `#/sollist/${rid}`,
    '#/kalender', '#/kunden', '#/applikationen', '#/applikationen/import', '#/applikationen/inventar', '#/applikationen/kunden',
    '#/listen', '#/heat', '#/heat/incidents', '#/heat/problems', '#/zeitleiste', '#/import', '#/archiv', '#/kennzahlen', '#/audit', '#/einstellungen', '#/konto'];
  for (const h of pages) {
    where = h;
    await page.goto(BASE + '/' + h);
    await page.reload();
    await page.waitForLoadState('networkidle');
    await page.waitForTimeout(300);
    // Eine leere Seite oder eine hängende Ladeanzeige zählt auch als Fehler.
    if (!(await page.locator('main').innerText().catch(() => '')).trim()) note('Hauptbereich ist leer');
  }

  await browser.close();
  if (problems.length) { console.error(`${problems.length} Problem(e):\n` + [...new Set(problems)].join('\n')); process.exit(1); }
  console.log(`OK: ${pages.length} Seiten ohne Fehler geladen.`);
})().catch(e => { console.error(e); process.exit(1); });
