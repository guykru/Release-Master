// Durchgehender Test des Hauptablaufs im Browser (Optimierung 7): anmelden, Release anlegen, Eintrag erfassen und
// ausfüllen, zur Prüfung geben, freigeben, Release Notes ansehen. Dazu auf jeder Station ein Barrierefreiheits-Check
// mit axe (WCAG 2.1 A/AA). Läuft in CI nach smoke.js auf derselben Installation (dort ist der Benutzer ci angelegt).
const { chromium } = require('playwright');
const { AxeBuilder } = require('@axe-core/playwright');
const BASE = process.env.RM_URL || 'http://127.0.0.1:5080';
const PW = 'ci-passwort-lang-genug';
const TITLE = 'Neue Zahlungsübersicht im E-Banking';

let page = null;
(async () => {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-CH' });
  page = await ctx.newPage();
  const problems = [], a11y = [];
  let where = 'Start';
  const note = (m) => problems.push(`[${where}] ${m}`);
  page.on('pageerror', e => note('Skriptfehler: ' + e.message));
  page.on('console', m => { if (m.type() === 'error' && !(where === 'Anmeldung' && /401/.test(m.text()))) note('Konsole: ' + m.text()); });
  page.on('response', r => { if (r.status() >= 500) note(`Serverfehler ${r.status()}: ${r.url()}`); });

  const step = (name) => { where = name; console.log('· ' + name); };
  // Schwere und kritische Verstösse brechen den Test ab, leichtere werden nur aufgelistet.
  const axe = async (name) => {
    await page.waitForLoadState('networkidle');
    const r = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
    for (const v of r.violations) {
      const line = `[${name}] ${v.impact}: ${v.id} (${v.nodes.length}×) ${v.help} · ${v.nodes.slice(0, 3).map(n => n.target.join(' ')).join(' | ')}`;
      if (v.impact === 'critical' || v.impact === 'serious') a11y.push(line); else console.log('  Hinweis ' + line);
    }
  };

  step('Anmeldung');
  await page.goto(BASE);
  await page.getByLabel('Benutzername').waitFor();
  await axe('Anmeldung');
  await page.getByLabel('Benutzername').fill('ci');
  await page.getByLabel('Passwort', { exact: true }).fill(PW);
  await page.getByRole('button', { name: 'Anmelden', exact: true }).click();
  await page.getByRole('heading', { name: 'Releases', exact: true }).waitFor();
  await axe('Übersicht');

  step('Release anlegen');
  const nameField = page.getByLabel('Neues Release', { exact: true });
  if (!(await nameField.isVisible())) await page.getByRole('button', { name: 'Neues Release', exact: true }).click();
  await nameField.fill('Durchlauf 2027.02');
  await page.getByLabel('Kunde', { exact: true }).fill('Musterbank');
  await page.getByLabel('Einführung', { exact: true }).fill('2027-02-15');
  await page.getByRole('button', { name: 'Release anlegen', exact: true }).click();
  await page.waitForURL(/#\/release\/\d+$/);
  const rid = Number(page.url().match(/#\/release\/(\d+)$/)[1]);
  await page.getByRole('button', { name: 'Eintrag hinzufügen' }).first().waitFor();
  await axe('Cockpit');

  step('Eintrag erfassen');
  await page.getByRole('button', { name: 'Eintrag hinzufügen' }).first().click();
  const dlg = page.getByRole('dialog', { name: 'Neuer Eintrag' });
  await dlg.getByRole('textbox').fill(TITLE);
  await dlg.getByRole('button', { name: 'Anlegen', exact: true }).click();
  await page.waitForURL(/#\/eintrag\/\d+$/);
  const eid = Number(page.url().match(/#\/eintrag\/(\d+)$/)[1]);
  await page.getByLabel('Beschreibung für den Kunden').waitFor();
  await axe('Eintrag');

  step('Eintrag ausfüllen');
  await page.getByLabel('Beschreibung für den Kunden').fill('Die Übersicht zeigt alle Zahlungen der letzten 90 Tage auf einen Blick.');
  const ticket = page.getByPlaceholder('Nummer oder Betreff suchen, z. B. 10490');
  await ticket.fill('CHG-4711');
  await ticket.press('Escape');
  await page.getByPlaceholder('Name tippen oder aus der Liste wählen').fill('Anna Muster');
  await page.getByRole('textbox', { name: 'Testnachweis', exact: true }).fill('Testprotokoll vom 10.02.2027');
  await page.getByRole('group', { name: 'Rollback', exact: true }).getByRole('button').first().click();

  step('Zur Prüfung geben');
  const toReview = page.getByRole('button', { name: 'Zur Prüfung', exact: true });
  await toReview.waitFor();
  if (await toReview.isDisabled()) throw new Error('«Zur Prüfung» bleibt gesperrt: ' + await page.locator('.barhint').innerText());
  await toReview.click();
  await page.waitForURL(/#\/board\/\d+/);
  await page.getByText(TITLE).first().waitFor();
  await axe('Board');

  step('Freigeben');
  // Vier-Augen-Prinzip (Regel «Streng»): freigeben muss eine andere Person. ci legt dafür einen Prüfer an, der sich
  // in einem eigenen Browser-Kontext anmeldet; danach geht es als ci weiter.
  const created = await ctx.request.post(`${BASE}/api/users`, { data: { login: 'pruefer-ci', display: 'Prüfer CI', password: PW, roles: ['Prüfer'] } });
  if (!created.ok() && created.status() !== 409) throw new Error('Prüfer anlegen: ' + created.status() + ' ' + await created.text());
  const ctx2 = await browser.newContext({ viewport: { width: 1360, height: 900 }, locale: 'de-CH' });
  const main = page;
  page = await ctx2.newPage();
  page.on('pageerror', e => note('Skriptfehler: ' + e.message));
  await page.goto(BASE);
  // Das Startpasswort hat ci gesetzt: Bei der ersten Anmeldung verlangt die App ein eigenes. Gab es den Prüfer schon
  // (zweiter Lauf gegen denselben Server, 409), gilt bereits das eigene.
  const OWN = PW + '-eigen';
  await page.getByLabel('Benutzername').fill('pruefer-ci');
  await page.getByLabel('Passwort', { exact: true }).fill(created.ok() ? PW : OWN);
  await page.getByRole('button', { name: 'Anmelden', exact: true }).click();
  if (created.ok()) {
    await page.getByLabel('Neues Passwort', { exact: true }).waitFor();
    await axe('Anmeldung (eigenes Passwort)');
    await page.getByLabel('Neues Passwort', { exact: true }).fill(OWN);
    await page.getByLabel('Neues Passwort wiederholen').fill(OWN);
    await page.getByRole('button', { name: 'Anmelden', exact: true }).click();
  }
  await page.getByRole('heading', { name: 'Releases', exact: true }).waitFor();
  await page.goto(`${BASE}/#/eintrag/${eid}`);
  const approve = page.getByRole('button', { name: 'Eintrag freigeben', exact: true });
  await approve.waitFor();
  await axe('Eintrag (Prüfer)');
  await approve.click();
  await page.waitForURL(/#\/board\/\d+/);
  await ctx2.close();
  page = main;

  step('Release Notes');
  await page.goto(`${BASE}/#/notes/${rid}`);
  await page.getByText(TITLE).first().waitFor();
  await axe('Release Notes');

  step('Kalender');
  await page.goto(`${BASE}/#/kalender/2027-02`);
  await page.getByText('Durchlauf 2027.02').first().waitFor();
  await axe('Kalender');

  // Dunkles Design: dieselben Seiten noch einmal, mit Barrierefreiheits-Check und Bildschirmfoto (CI lädt sie hoch).
  step('Dunkles Design');
  await page.evaluate(() => localStorage.setItem('rm-theme', 'dunkel'));
  for (const [name, hash] of [['Übersicht', '#/'], ['Cockpit', `#/release/${rid}`], ['Eintrag', `#/eintrag/${eid}`], ['Board', `#/board/${rid}`],
    ['Release Notes', `#/notes/${rid}`], ['Kalender', '#/kalender/2027-02'], ['Einstellungen', '#/einstellungen']]) {
    where = 'Dunkel ' + name;
    await page.goto(`${BASE}/${hash}`);
    await page.reload();
    await page.waitForLoadState('networkidle');
    if (await page.evaluate(() => document.documentElement.getAttribute('data-theme')) !== 'dark') note('data-theme ist nicht dark');
    await axe('Dunkel ' + name);
    await page.screenshot({ path: `dunkel-${name.replace(/\W+/g, '-').toLowerCase()}.png`, fullPage: false });
  }
  await page.evaluate(() => localStorage.removeItem('rm-theme'));

  step('Ergebnis prüfen');
  const entry = await (await ctx.request.get(`${BASE}/api/entries/${eid}`)).json();
  const status = entry.status || (entry.entry && entry.entry.status);
  if (status !== 'Freigegeben') note('Eintrag hat Status ' + JSON.stringify(status) + ' statt Freigegeben');

  await browser.close();
  if (a11y.length) console.error(`Barrierefreiheit: ${a11y.length} schwere Verstösse:\n` + a11y.join('\n'));
  if (problems.length) console.error(`${problems.length} Problem(e):\n` + [...new Set(problems)].join('\n'));
  if (a11y.length || problems.length) process.exit(1);
  console.log('OK: Hauptablauf vom Anmelden bis zu den Release Notes, Barrierefreiheit ohne schwere Verstösse.');
})().catch(async e => {
  console.error(e);
  // Bildschirmfoto der Stelle, an der es hängt (CI lädt es als Artefakt hoch).
  if (page) await page.screenshot({ path: 'flow-fehler.png', fullPage: true }).catch(() => {});
  process.exit(1);
});
